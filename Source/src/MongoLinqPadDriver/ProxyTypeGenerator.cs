using System.IO;
using System.Reflection;
using System.Text;
using LINQPad.Extensibility.DataContext;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using MongoLinqPadDriver.Schema;

namespace MongoLinqPadDriver;

/// <summary>
/// Uses Roslyn to compile a dynamic assembly containing:
/// • One entity class per MongoDB collection field-set
/// • A TypedDataContext class with IMongoQueryable&lt;T&gt; properties per collection
/// LINQPad loads this assembly and uses TypedDataContext as the "this" object
/// inside queries, giving IntelliSense and the schema tree for free.
/// </summary>
public static class ProxyTypeGenerator
{
    private static readonly HashSet<string> _keywords = new(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked",
        "class", "const", "continue", "decimal", "default", "delegate", "do", "double", "else",
        "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
        "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params",
        "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed",
        "short", "sizeof", "stackalloc", "static", "string", "struct", "switch", "this",
        "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while",
    };

    // Sanitize MongoDB field/collection names into valid C# identifiers.
    internal static string Sanitize(string name)
    {
        if (string.IsNullOrEmpty(name))
            return "_unnamed";

        var sb = new StringBuilder();
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_'
                ? ch
                : '_');

        var result = sb.ToString();
        // Ensure doesn't start with a digit.
        return char.IsDigit(result[0])
            ? "_" + result
            : result;
    }

    /// <summary>
    /// Generates C# source, compiles it, and emits the assembly to
    /// <paramref name="assemblyToBuild" />.CodeBase as required by LINQPad.
    /// </summary>
    public static void BuildAssembly(Dictionary<string, InferredSchema> schemas,
        AssemblyName assemblyToBuild,
        string nameSpace,
        string typeName,
        string connectionString,
        string databaseName,
        DynamicDataContextDriver driver,
        IConnectionInfo cxInfo)
    {
        var sources = new List<string>();

        // 1. Generate entity classes for all collections.
        var entityNames = new Dictionary<string, string>(); // collectionName → className
        foreach (var (colName, schema) in schemas)
        {
            var className = Sanitize(colName);
            entityNames[colName] = className;
            sources.Add(GenerateEntityClass(className, schema.Fields, nameSpace));
        }

        // 2. Generate the TypedDataContext.
        sources.Add(GenerateDataContext(typeName, nameSpace, entityNames, connectionString, databaseName));

        // 3. Compile.
        var refPaths = GetReferences(driver, cxInfo);
        var compilationInput = new CompilationInput
        {
            SourceCode = sources.ToArray(),
            FilePathsToReference = refPaths,
#pragma warning disable SYSLIB0044
            OutputPath = assemblyToBuild.CodeBase,
#pragma warning restore SYSLIB0044
        };

        var result = DataContextDriver.CompileSource(compilationInput);
        if (result.Errors.Length > 0)
        {
            throw new InvalidOperationException(
                "MongoLinqPadDriver: proxy compilation failed:\n" +
                string.Join("\n", result.Errors));
        }
    }

    /// <summary>
    /// Multi-database variant: generates one per-database context class per database,
    /// a TypedDataContext with a property per database, and entity classes prefixed
    /// with the database name to avoid cross-database naming collisions.
    /// </summary>
    public static void BuildAssemblyMultiDb(Dictionary<string, Dictionary<string, InferredSchema>> dbSchemas,
        AssemblyName assemblyToBuild,
        string nameSpace,
        string typeName,
        string connectionString,
        DynamicDataContextDriver driver,
        IConnectionInfo cxInfo)
    {
        var sources = new List<string>();

        // Entity classes and per-database context classes, one database at a time.
        // Entity class names are prefixed with the sanitized database name to avoid
        // collisions when two databases have a collection of the same name.
        var dbEntityMaps = new Dictionary<string, Dictionary<string, string>>(); // dbName → (colName → entityClassName)

        foreach (var (dbName, schemas) in dbSchemas)
        {
            var dbPrefix = Sanitize(dbName);
            var entityNames = new Dictionary<string, string>();

            foreach (var (colName, schema) in schemas)
            {
                var className = $"{dbPrefix}_{Sanitize(colName)}";
                entityNames[colName] = className;
                sources.Add(GenerateEntityClass(className, schema.Fields, nameSpace));
            }

            dbEntityMaps[dbName] = entityNames;
            sources.Add(GenerateDbContext(dbName, nameSpace, entityNames));
        }

        // Main TypedDataContext with one property per database.
        sources.Add(GenerateMultiDbDataContext(typeName, nameSpace, dbSchemas.Keys.ToList(), connectionString));

        var refPaths = GetReferences(driver, cxInfo);
        var compilationInput = new CompilationInput
        {
            SourceCode = sources.ToArray(),
            FilePathsToReference = refPaths,
#pragma warning disable SYSLIB0044
            OutputPath = assemblyToBuild.CodeBase,
#pragma warning restore SYSLIB0044
        };

        var result = DataContextDriver.CompileSource(compilationInput);
        if (result.Errors.Length > 0)
        {
            throw new InvalidOperationException(
                "MongoLinqPadDriver: proxy compilation failed:\n" +
                string.Join("\n", result.Errors));
        }
    }

    // Generates a per-database context class: one IMongoQueryable<T> property per collection.
    private static string GenerateDbContext(string dbName,
        string nameSpace,
        Dictionary<string, string> entityNames) // colName → entityClassName
    {
        var dbPrefix = Sanitize(dbName);
        var contextClass = $"{dbPrefix}Context";
        var sb = new StringBuilder();

        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using System.Linq;");
        sb.AppendLine("using MongoDB.Driver;");
        sb.AppendLine("using MongoDB.Driver.Linq;");
        sb.AppendLine($"namespace {nameSpace} {{");
        sb.AppendLine($"    public class {contextClass} {{");
        sb.AppendLine("        private readonly IMongoDatabase _db;");
        sb.AppendLine($"        public {contextClass}(IMongoClient client) {{");
        sb.AppendLine($"            _db = client.GetDatabase(\"{dbName}\");");
        sb.AppendLine("        }");
        sb.AppendLine();

        foreach (var (colName, className) in entityNames)
        {
            var propName = Sanitize(colName);
            if (IsCSharpKeyword(propName))
                propName = "@" + propName;

            sb.AppendLine($"        /// <summary>MongoDB collection: {colName}</summary>");
            sb.AppendLine($"        public IQueryable<{className}> {propName} =>");
            sb.AppendLine($"            _db.GetCollection<{className}>(\"{colName}\").AsQueryable();");
            sb.AppendLine();
            sb.AppendLine($"        public IMongoCollection<{className}> {propName}Collection =>");
            sb.AppendLine($"            _db.GetCollection<{className}>(\"{colName}\");");
            sb.AppendLine();
        }

        sb.AppendLine("        public IMongoDatabase Database => _db;");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        return sb.ToString();
    }

    // Generates the main TypedDataContext for multi-database mode.
    // One property per database that returns a per-database context object.
    private static string GenerateMultiDbDataContext(string typeName,
        string nameSpace,
        List<string> dbNames,
        string connectionString)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using MongoDB.Driver;");
        sb.AppendLine($"namespace {nameSpace} {{");
        sb.AppendLine($"    public class {typeName} : IDisposable {{");
        sb.AppendLine("        private readonly IMongoClient _client;");
        sb.AppendLine();
        sb.AppendLine($"        public {typeName}(string connectionString) {{");
        sb.AppendLine("            _client = new MongoClient(connectionString);");
        sb.AppendLine("        }");
        sb.AppendLine();

        foreach (var dbName in dbNames)
        {
            var dbProp = Sanitize(dbName);
            if (IsCSharpKeyword(dbProp))
                dbProp = "@" + dbProp;

            var contextClass = $"{Sanitize(dbName)}Context";
            sb.AppendLine($"        /// <summary>MongoDB database: {dbName}</summary>");
            sb.AppendLine($"        public {contextClass} {dbProp} => new {contextClass}(_client);");
            sb.AppendLine();
        }

        sb.AppendLine("        public IMongoClient Client => _client;");
        sb.AppendLine("        public IMongoDatabase GetDatabase(string name) => _client.GetDatabase(name);");
        sb.AppendLine();
        sb.AppendLine("        public void Dispose() { /* MongoClient pools connections - nothing to dispose */ }");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        return sb.ToString();
    }

    private static string GenerateEntityClass(string className,
        List<InferredField> fields,
        string nameSpace,
        int depth = 0)
    {
        var indent = new string(' ', (depth + 1) * 4);
        var sb = new StringBuilder();

        if (depth == 0)
        {
            sb.AppendLine("using System;");
            sb.AppendLine("using System.Collections.Generic;");
            sb.AppendLine("using MongoDB.Bson;");
            sb.AppendLine("using MongoDB.Bson.Serialization.Attributes;");
            sb.AppendLine($"namespace {nameSpace} {{");
        }

        sb.AppendLine($"{indent}public class {className} {{");

        foreach (var field in fields)
        {
            var propName = Sanitize(field.Name);
            // Handle reserved C# keywords.
            if (IsCSharpKeyword(propName))
                propName = "@" + propName;

            // Emit BsonElement to handle field names that differ from prop names.
            sb.AppendLine($"{indent}    [BsonElement(\"{field.Name}\")]");

            if (field is { NestedFields: not null, ClrType: null })
            {
                // Nested object or array of objects.
                var nestedClassName = $"{className}_{propName}";
                var nestedType = field.IsArray
                    ? $"List<{nestedClassName}>"
                    : nestedClassName;

                sb.AppendLine($"{indent}    public {nestedType}? {propName} {{ get; set; }}");

                // Inline nested class definition (within the parent class).
                sb.AppendLine($"{indent}    public class {nestedClassName} {{");
                foreach (var nf in field.NestedFields)
                {
                    var nPropName = Sanitize(nf.Name);
                    if (IsCSharpKeyword(nPropName))
                        nPropName = "@" + nPropName;

                    var nType = nf.ClrType is null
                        ? "object"
                        : ToCSharpTypeName(nf.ClrType);

                    sb.AppendLine($"{indent}        [BsonElement(\"{nf.Name}\")]");
                    sb.AppendLine($"{indent}        public {nType}? {nPropName} {{ get; set; }}");
                }

                sb.AppendLine($"{indent}    }}");
            }
            else
            {
                var clrType = field.ClrType ?? typeof(object);
                var typeName2 = ToCSharpTypeName(clrType);
                // Make value types nullable so missing fields don't throw.
                var nullable = clrType.IsValueType
                    ? "?"
                    : string.Empty;

                sb.AppendLine($"{indent}    public {typeName2}{nullable} {propName} {{ get; set; }}");
            }
        }

        sb.AppendLine($"{indent}}}");

        if (depth == 0)
            sb.AppendLine("}");

        return sb.ToString();
    }

    private static string GenerateDataContext(string typeName,
        string nameSpace,
        Dictionary<string, string> entityNames, // colName → className
        string connectionString,
        string databaseName)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using System.Linq;");
        sb.AppendLine("using MongoDB.Driver;");
        sb.AppendLine("using MongoDB.Driver.Linq;");
        sb.AppendLine($"namespace {nameSpace} {{");
        sb.AppendLine($"    public class {typeName} : IDisposable {{");
        sb.AppendLine("        private readonly IMongoClient _client;");
        sb.AppendLine("        private readonly IMongoDatabase _db;");
        sb.AppendLine();
        sb.AppendLine($"        public {typeName}(string connectionString, string databaseName) {{");
        sb.AppendLine("            _client = new MongoClient(connectionString);");
        sb.AppendLine("            _db = _client.GetDatabase(databaseName);");
        sb.AppendLine("        }");
        sb.AppendLine();

        foreach (var (colName, className) in entityNames)
        {
            var propName = Sanitize(colName);
            if (IsCSharpKeyword(propName))
                propName = "@" + propName;

            sb.AppendLine($"        /// <summary>MongoDB collection: {colName}</summary>");
            sb.AppendLine($"        public IQueryable<{className}> {propName} =>");
            sb.AppendLine($"            _db.GetCollection<{className}>(\"{colName}\").AsQueryable();");
            sb.AppendLine();
            // Also expose raw collection for when the user wants Builders<T> etc.
            sb.AppendLine($"        public IMongoCollection<{className}> {propName}Collection =>");
            sb.AppendLine($"            _db.GetCollection<{className}>(\"{colName}\");");
            sb.AppendLine();
        }

        // Helper to get BsonDocument collection for ad-hoc raw queries.
        sb.AppendLine("        /// <summary>Get any collection as raw BsonDocument for ad-hoc queries.</summary>");
        sb.AppendLine("        public IMongoCollection<MongoDB.Bson.BsonDocument> RawCollection(string name) =>");
        sb.AppendLine("            _db.GetCollection<MongoDB.Bson.BsonDocument>(name);");
        sb.AppendLine();
        sb.AppendLine("        public IMongoDatabase Database => _db;");
        sb.AppendLine("        public IMongoClient Client => _client;");
        sb.AppendLine();
        sb.AppendLine("        public void Dispose() { /* MongoClient pools connections - nothing to dispose */ }");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        return sb.ToString();
    }

    private static string[] GetReferences(DynamicDataContextDriver driver, IConnectionInfo cxInfo)
    {
        var stdRefs = DataContextDriver.GetCoreFxReferenceAssemblies(cxInfo);

        var extraPaths = new List<string>
        {
            typeof(MongoClient).Assembly.Location,
            typeof(BsonDocument).Assembly.Location,
            typeof(BsonElementAttribute).Assembly.Location,
        };

        // MongoDB.Driver.Core defines IAsyncCursorSource<> / IAsyncCursor<>.
        // Resolve by name to avoid type-forwarding hiding the real assembly.
        var coreLocation = AppDomain.CurrentDomain
            .GetAssemblies()
            .FirstOrDefault(p => p.GetName().Name == "MongoDB.Driver.Core")
            ?.Location;

        if (coreLocation != null)
            extraPaths.Add(coreLocation);

        return stdRefs
            .Concat(extraPaths.Distinct().Where(File.Exists))
            .ToArray();
    }

    private static string ToCSharpTypeName(Type type)
    {
        if (type == typeof(string))
            return "string";

        if (type == typeof(int))
            return "int";

        if (type == typeof(long))
            return "long";

        if (type == typeof(double))
            return "double";

        if (type == typeof(decimal))
            return "decimal";

        if (type == typeof(bool))
            return "bool";

        if (type == typeof(byte[]))
            return "byte[]";

        if (type == typeof(Guid))
            return "Guid";

        if (type == typeof(DateTime))
            return "DateTime";

        if (type == typeof(object))
            return "object";

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>))
            return $"List<{ToCSharpTypeName(type.GetGenericArguments()[0])}>";

        return type.Name;
    }

    private static bool IsCSharpKeyword(string name) => _keywords.Contains(name);
}
