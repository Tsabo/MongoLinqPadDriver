using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MongoLinqPadDriver.Schema;

/// <summary>
/// Persists inferred schemas to disk so LINQPad can reconnect instantly
/// without re-sampling MongoDB on every restart.
/// Cache invalidation occurs when:
/// 1. Connection settings change (different hash → different file).
/// 2. The TTL expires (configurable; 0 = always re-sample).
/// 3. The set of collection names in the database has changed.
/// </summary>
internal static class SchemaCache
{
    private static readonly string _cacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MongoLinqPadDriver", "schema-cache");

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Attempts to load a valid cached schema for the given key and collection list.
    /// Returns null on any cache miss: file absent, TTL expired, or collections changed.
    /// </summary>
    public static Dictionary<string, InferredSchema>? TryLoad(string cacheKey,
        int ttlHours,
        IReadOnlyList<string> currentCollections)
    {
        if (ttlHours <= 0)
            return null;

        var path = CacheFilePath(cacheKey);
        if (!File.Exists(path))
            return null;

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            var entry = JsonSerializer.Deserialize<CacheFile>(json, _jsonOptions);
            if (entry is null || entry.Version != 1)
                return null;

            if ((DateTime.UtcNow - entry.CachedAt).TotalHours > ttlHours)
                return null;

            var cachedCols = new HashSet<string>(entry.CollectionNames, StringComparer.Ordinal);
            var currentCols = new HashSet<string>(currentCollections, StringComparer.Ordinal);
            if (!cachedCols.SetEquals(currentCols))
                return null;

            return entry.Schemas.ToDictionary(
                kvp => kvp.Key,
                kvp => DeserializeSchema(kvp.Key, kvp.Value),
                StringComparer.Ordinal);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Saves the inferred schema to cache. Failures are silently swallowed.</summary>
    public static void Save(string cacheKey, Dictionary<string, InferredSchema> schemas)
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
            var entry = new CacheFile
            {
                Version = 1,
                CachedAt = DateTime.UtcNow,
                CollectionNames = [.. schemas.Keys.OrderBy(p => p)],
                Schemas = schemas.ToDictionary(
                    kvp => kvp.Key,
                    kvp => SerializeSchema(kvp.Value),
                    StringComparer.Ordinal),
            };

            var json = JsonSerializer.Serialize(entry, _jsonOptions);
            File.WriteAllText(CacheFilePath(cacheKey), json, Encoding.UTF8);
        }
        catch
        {
            // Non-fatal: caching is best-effort.
        }
    }

    /// <summary>
    /// Computes the cache key for a single database's schema.
    /// Including the database name means multi-db connections get one file per database.
    /// </summary>
    public static string ComputeCacheKey(string connectionString,
        DatabaseSelectionMode mode,
        string dbName,
        int sampleSize,
        bool inferNested,
        string excludedCollections,
        string schemaOverridesPath = "")
    {
        // Include the sidecar's last-write time so editing the file busts the cache
        // without requiring the user to change the path or manually clear the cache.
        var sidecarStamp = !string.IsNullOrWhiteSpace(schemaOverridesPath) && File.Exists(schemaOverridesPath)
            ? File.GetLastWriteTimeUtc(schemaOverridesPath).Ticks.ToString()
            : string.Empty;

        var raw = string.Join("\0",
            connectionString, (int)mode, dbName, sampleSize, inferNested, excludedCollections,
            schemaOverridesPath, sidecarStamp);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string CacheFilePath(string key) =>
        Path.Combine(_cacheDir, $"{key}.json");

    private static string? SerializeType(Type? type)
    {
        if (type is null)
            return null;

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

        if (type == typeof(DateTime))
            return "DateTime";

        if (type == typeof(object))
            return "object";

        if (type == typeof(Guid))
            return "Guid";

        if (type == typeof(byte[]))
            return "byte[]";

        if (type == typeof(List<object>))
            return "List<object>";

        return type.AssemblyQualifiedName;
    }

    private static Type? DeserializeType(string? value) => value switch
    {
        null => null,
        "string" => typeof(string),
        "int" => typeof(int),
        "long" => typeof(long),
        "double" => typeof(double),
        "decimal" => typeof(decimal),
        "bool" => typeof(bool),
        "DateTime" => typeof(DateTime),
        "Guid" => typeof(Guid),
        "object" => typeof(object),
        "byte[]" => typeof(byte[]),
        "List<object>" => typeof(List<object>),
        var _ => Type.GetType(value),
    };

    private static CacheFile.FieldDto SerializeField(InferredField field) => new()
    {
        Name = field.Name,
        ClrType = SerializeType(field.ClrType),
        NestedFields = field.NestedFields?.Select(SerializeField).ToList(),
        IsArray = field.IsArray,
    };

    private static InferredField DeserializeField(CacheFile.FieldDto dto) => new(
        dto.Name,
        DeserializeType(dto.ClrType),
        dto.NestedFields?.Select(DeserializeField).ToList(),
        dto.IsArray);

    private static CacheFile.SchemaDto SerializeSchema(InferredSchema schema) => new()
    {
        Fields = schema.Fields.Select(SerializeField).ToList(),
        Error = schema.Error,
    };

    private static InferredSchema DeserializeSchema(string collectionName, CacheFile.SchemaDto dto) =>
        new(collectionName, dto.Fields.Select(DeserializeField).ToList()) { Error = dto.Error };

    private sealed class CacheFile
    {
        public int Version { get; init; }
        public DateTime CachedAt { get; init; }
        public List<string> CollectionNames { get; init; } = [];
        public Dictionary<string, SchemaDto> Schemas { get; init; } = new(StringComparer.Ordinal);

        public sealed class FieldDto
        {
            public string Name { get; init; } = "";
            public string? ClrType { get; init; }
            public List<FieldDto>? NestedFields { get; init; }
            public bool IsArray { get; init; }
        }

        public sealed class SchemaDto
        {
            public List<FieldDto> Fields { get; init; } = [];
            public string? Error { get; init; }
        }
    }
}
