using System.IO;
using System.Reflection;
using LINQPad.Extensibility.DataContext;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoLinqPadDriver.Schema;

namespace MongoLinqPadDriver;

/// <summary>
/// The main LINQPad driver entry point.
/// LINQPad discovers this class because it implements DynamicDataContextDriver.
/// The driver:
/// 1. Shows a WPF connection dialog (MongoConnectionDialog).
/// 2. Samples MongoDB collections to infer document shapes.
/// 3. Uses Roslyn to compile a dynamic proxy assembly with typed entity
/// classes and a TypedDataContext exposing IMongoQueryable&lt;T&gt; per collection.
/// 4. Returns ExplorerItems so the schema pane shows collections + fields.
/// </summary>
// ReSharper disable once UnusedType.Global
public class MongoDriver : DynamicDataContextDriver
{
    public override string Name => "MongoDB (Dynamic)";
    public override string Author => "Jeremy";

    public override string GetConnectionDescription(IConnectionInfo cxInfo)
        => new ConnectionProperties(cxInfo).GetDisplayName();

    public override bool ShowConnectionDialog(IConnectionInfo cxInfo, ConnectionDialogOptions opts)
    {
        var props = new ConnectionProperties(cxInfo);
        var dialog = new MongoConnectionDialog(props);
        var ok = dialog.ShowDialog() == true;
        return ok;
    }

    /// <summary>
    /// Called by LINQPad when the user connects or refreshes the schema.
    /// Must compile an assembly into <paramref name="assemblyToBuild" />.CodeBase
    /// that contains a class named <paramref name="typeName" /> in
    /// <paramref name="nameSpace" />.
    /// </summary>
    public override List<ExplorerItem> GetSchemaAndBuildAssembly(IConnectionInfo cxInfo,
        AssemblyName assemblyToBuild,
        ref string nameSpace,
        ref string typeName)
    {
        var props = new ConnectionProperties(cxInfo);

        MongoClientSettings settings;
        try
        {
            settings = MongoClientSettings.FromConnectionString(props.ConnectionString);
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(10);
            settings.ConnectTimeout = TimeSpan.FromSeconds(10);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Cannot connect to MongoDB: {ex.Message}", ex);
        }

        using var client = new MongoClient(settings);
        try
        {
            client.GetDatabase("admin").RunCommand<BsonDocument>(new BsonDocument("ping", 1));
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Cannot connect to MongoDB: {ex.Message}", ex);
        }

        if (props.DatabaseMode == DatabaseSelectionMode.AllDatabases)
        {
            var excluded = props.ExcludedCollectionSet;
            var dbNames = client.ListDatabaseNames().ToList().Order().ToList();

            var allDbSchemas = new Dictionary<string, Dictionary<string, InferredSchema>>();
            foreach (var dbName in dbNames)
            {
                var db = client.GetDatabase(dbName);
                var collections = db.ListCollectionNames()
                    .ToList()
                    .Where(p => !excluded.Contains(p))
                    .Order()
                    .ToList();

                if (collections.Count == 0)
                    continue;

                var cacheKey = SchemaCache.ComputeCacheKey(
                    props.ConnectionString, props.DatabaseMode, dbName,
                    props.SampleSize, props.InferNestedTypes, props.ExcludedCollections,
                    props.SchemaOverridesPath);

                var dbSchemas = SchemaCache.TryLoad(cacheKey, props.CacheTtlHours, collections);
                if (dbSchemas is null)
                {
                    var inferrer = new SchemaInferrer(db, props.SampleSize, props.InferNestedTypes);
                    dbSchemas = inferrer.InferAll(collections);
                    dbSchemas = SchemaOverrideApplier.Apply(dbSchemas, props.SchemaOverridesPath);
                    SchemaCache.Save(cacheKey, dbSchemas);
                }

                allDbSchemas[dbName] = dbSchemas;
            }

            ProxyTypeGenerator.BuildAssemblyMultiDb(
                allDbSchemas,
                assemblyToBuild,
                nameSpace,
                typeName,
                props.ConnectionString,
                this,
                cxInfo);

            return BuildExplorerItemsMultiDb(allDbSchemas);
        }
        else
        {
            // Single-database mode.
            IMongoDatabase db;
            try
            {
                db = client.GetDatabase(props.DatabaseName);
                db.RunCommand<BsonDocument>(new BsonDocument("ping", 1));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Cannot connect to database '{props.DatabaseName}': {ex.Message}", ex);
            }

            var allCollections = db.ListCollectionNames().ToList();
            var excluded = props.ExcludedCollectionSet;
            var collections = allCollections
                .Where(p => !excluded.Contains(p))
                .Order()
                .ToList();

            var cacheKey = SchemaCache.ComputeCacheKey(
                props.ConnectionString, props.DatabaseMode, props.DatabaseName,
                props.SampleSize, props.InferNestedTypes, props.ExcludedCollections,
                props.SchemaOverridesPath);

            var schemas = SchemaCache.TryLoad(cacheKey, props.CacheTtlHours, collections);
            if (schemas is null)
            {
                var inferrer = new SchemaInferrer(db, props.SampleSize, props.InferNestedTypes);
                schemas = inferrer.InferAll(collections);
                schemas = SchemaOverrideApplier.Apply(schemas, props.SchemaOverridesPath);
                SchemaCache.Save(cacheKey, schemas);
            }

            ProxyTypeGenerator.BuildAssembly(
                schemas,
                assemblyToBuild,
                nameSpace,
                typeName,
                props.ConnectionString,
                props.DatabaseName,
                this,
                cxInfo);

            return BuildExplorerItems(schemas);
        }
    }

    /// <summary>
    /// Tells LINQPad what constructor parameters TypedDataContext expects.
    /// Must match the constructor signature emitted by ProxyTypeGenerator.
    /// </summary>
    public override ParameterDescriptor[] GetContextConstructorParameters(IConnectionInfo cxInfo)
    {
        var props = new ConnectionProperties(cxInfo);
        if (props.DatabaseMode == DatabaseSelectionMode.AllDatabases)
            return [new ParameterDescriptor("connectionString", "System.String")];

        return
        [
            new ParameterDescriptor("connectionString", "System.String"),
            new ParameterDescriptor("databaseName", "System.String"),
        ];
    }

    /// <summary>
    /// Supplies the actual values to pass to the TypedDataContext constructor.
    /// </summary>
    public override object[] GetContextConstructorArguments(IConnectionInfo cxInfo)
    {
        var props = new ConnectionProperties(cxInfo);
        if (props.DatabaseMode == DatabaseSelectionMode.AllDatabases)
            return [props.ConnectionString];

        return [props.ConnectionString, props.DatabaseName];
    }

    /// <summary>
    /// These assemblies are added to every query's compilation.
    /// Users can write MongoDB query code without manual #r directives.
    /// </summary>
    public override IEnumerable<string> GetNamespacesToAdd(IConnectionInfo cxInfo) =>
    [
        "MongoDB.Driver",
        "MongoDB.Driver.Linq",
        "MongoDB.Bson",
        "MongoDB.Bson.Serialization.Attributes",
        "System.Linq",
        "System.Collections.Generic",
    ];

    public override IEnumerable<string> GetAssembliesToAdd(IConnectionInfo cxInfo)
    {
        var paths = new List<string>
        {
            typeof(MongoClient).Assembly.Location,
            typeof(BsonDocument).Assembly.Location,
        };

        // MongoDB.Driver.Core defines IAsyncCursorSource<> and IAsyncCursor<>.
        // We look it up by name from the already-loaded assemblies to avoid
        // type-forwarding from MongoDB.Driver masking the real declaring assembly.
        var coreLocation = AppDomain.CurrentDomain
            .GetAssemblies()
            .FirstOrDefault(p => p.GetName().Name == "MongoDB.Driver.Core")
            ?.Location;

        if (coreLocation != null)
            paths.Add(coreLocation);

        return paths.Distinct().Where(File.Exists);
    }

    private static List<ExplorerItem> BuildExplorerItemsMultiDb(Dictionary<string, Dictionary<string, InferredSchema>> dbSchemas)
    {
        var items = new List<ExplorerItem>();
        foreach (var (dbName, schemas) in dbSchemas.OrderBy(p => p.Key))
        {
            var dbProp = ProxyTypeGenerator.Sanitize(dbName);
            var dbItem = new ExplorerItem(dbName, ExplorerItemKind.Schema, ExplorerIcon.LinkedDatabase)
            {
                Children = BuildExplorerItems(schemas, dbProp),
            };

            items.Add(dbItem);
        }

        return items;
    }

    private static List<ExplorerItem> BuildExplorerItems(Dictionary<string, InferredSchema> schemas,
        string? dragPrefix = null)
    {
        var items = new List<ExplorerItem>();

        foreach (var (colName, schema) in schemas.OrderBy(p => p.Key))
        {
            var colProp = ProxyTypeGenerator.Sanitize(colName);
            var drag = dragPrefix is null
                ? colProp
                : $"{dragPrefix}.{colProp}";

            var colItem = new ExplorerItem(colName, ExplorerItemKind.QueryableObject, ExplorerIcon.Table)
            {
                IsEnumerable = true,
                ToolTipText = schema.Error is not null
                    ? $"⚠ Error sampling: {schema.Error}"
                    : $"Collection '{colName}' — {schema.Fields.Count} inferred fields",
                DragText = drag,
                Children = BuildFieldItems(schema.Fields),
            };

            items.Add(colItem);
        }

        return items;
    }

    private static List<ExplorerItem> BuildFieldItems(List<InferredField> fields)
    {
        var items = new List<ExplorerItem>();
        foreach (var field in fields.OrderBy(p => p.Name))
        {
            string typeLabel;
            List<ExplorerItem>? children = null;

            if (field.NestedFields != null)
            {
                typeLabel = field.IsArray
                    ? "object[]"
                    : "object";

                children = BuildFieldItems(field.NestedFields);
            }
            else
                typeLabel = field.ClrType is null
                    ? "object"
                    : SimpleName(field.ClrType);

            var item = new ExplorerItem(
                $"{field.Name}  ({typeLabel})",
                ExplorerItemKind.Property,
                ExplorerIcon.Column)
            {
                DragText = field.Name,
                Children = children ?? [],
            };

            items.Add(item);
        }

        return items;
    }

    private static string SimpleName(Type type)
    {
        if (type == typeof(string))
            return "string";

        if (type == typeof(int))
            return "int";

        if (type == typeof(long))
            return "long";

        if (type == typeof(double))
            return "double";

        if (type == typeof(bool))
            return "bool";

        if (type == typeof(DateTime))
            return "DateTime";

        if (type == typeof(object))
            return "object";

        if (!type.IsGenericType)
            return type.Name;

        var args = string.Join(", ", type.GetGenericArguments().Select(SimpleName));
        return $"{type.Name[..type.Name.IndexOf('`')]}<{args}>";
    }
}
