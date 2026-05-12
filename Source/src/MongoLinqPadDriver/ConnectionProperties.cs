using System.Xml.Linq;
using LINQPad.Extensibility.DataContext;

namespace MongoLinqPadDriver;

/// <summary>
/// Wraps LINQPad's IConnectionInfo.DriverData XElement with strongly-typed
/// properties.  LINQPad persists this XML between sessions automatically.
/// </summary>
public class ConnectionProperties(IConnectionInfo cxInfo)
{
    private XElement Data => cxInfo.DriverData;

    /// <summary>Full MongoDB connection string, e.g. mongodb://localhost:27017</summary>
    public string ConnectionString
    {
        get => (string?)Data.Element("ConnectionString") ?? "mongodb://localhost:27017";
        set => Data.SetElementValue("ConnectionString", value);
    }

    public DatabaseSelectionMode DatabaseMode
    {
        get => Enum.TryParse<DatabaseSelectionMode>((string?)Data.Element("DatabaseMode"), out var value)
            ? value
            : DatabaseSelectionMode.SpecificDatabase;
        set => Data.SetElementValue("DatabaseMode", value.ToString());
    }

    /// <summary>Target database name (used when DatabaseMode is SpecificDatabase).</summary>
    public string DatabaseName
    {
        get => (string?)Data.Element("DatabaseName") ?? string.Empty;
        set => Data.SetElementValue("DatabaseName", value);
    }

    /// <summary>
    /// How many documents to sample per collection when inferring the schema.
    /// More = more accurate, slower.  Fewer = faster, may miss sparse fields.
    /// </summary>
    public int SampleSize
    {
        get => int.TryParse((string?)Data.Element("SampleSize"), out var value)
            ? value
            : 200;
        set => Data.SetElementValue("SampleSize", value);
    }

    /// <summary>
    /// When true, nested sub-documents are recursively emitted as nested
    /// C# classes.  When false they are typed as BsonDocument.
    /// </summary>
    public bool InferNestedTypes
    {
        get => !bool.TryParse((string?)Data.Element("InferNestedTypes"), out var value) || value;
        set => Data.SetElementValue("InferNestedTypes", value);
    }

    /// <summary>
    /// Comma-separated list of collection names to exclude from schema inference.
    /// Useful for very large collections you never want to sample.
    /// </summary>
    public string ExcludedCollections
    {
        get => (string?)Data.Element("ExcludedCollections") ?? string.Empty;
        set => Data.SetElementValue("ExcludedCollections", value);
    }

    /// <summary>
    /// Optional path to a JSON sidecar file that overrides or extends the inferred schema.
    /// When empty, no overrides are applied.
    /// </summary>
    public string SchemaOverridesPath
    {
        get => (string?)Data.Element("SchemaOverridesPath") ?? string.Empty;
        set => Data.SetElementValue("SchemaOverridesPath", value);
    }

    public HashSet<string> ExcludedCollectionSet =>
        ExcludedCollections
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// How many hours to keep the cached schema before re-sampling MongoDB.
    /// Set to 0 to disable caching and always re-sample on connect.
    /// </summary>
    public int CacheTtlHours
    {
        get => int.TryParse((string?)Data.Element("CacheTtlHours"), out var value)
            ? value
            : 24;
        set => Data.SetElementValue("CacheTtlHours", value);
    }

    /// <summary>
    /// When true, LINQPad shows its red "Production" warning banner for this
    /// connection, helping prevent accidental writes to live data.
    /// Stored directly on IConnectionInfo (not in DriverData XML).
    /// </summary>
    public bool IsProduction
    {
        get => cxInfo.IsProduction;
        set => cxInfo.IsProduction = value;
    }

    public string GetDisplayName()
    {
        if (DatabaseMode == DatabaseSelectionMode.AllDatabases)
            return "MongoDB › (all databases)";

        var db = string.IsNullOrWhiteSpace(DatabaseName)
            ? "(no db)"
            : DatabaseName;

        return $"MongoDB › {db}";
    }
}
