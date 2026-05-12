using System.IO;
using MongoLinqPadDriver.Schema;

namespace MongoLinqPadDriver.Tests;

public class SchemaCacheTests
{
    private readonly List<string> _keysToCleanup = [];

    private string MakeUniqueKey()
    {
        // GUID in the connection string guarantees a key no real LINQPad session would produce
        var key = SchemaCache.ComputeCacheKey(
            $"mongodb://test-only/{Guid.NewGuid()}",
            DatabaseSelectionMode.SpecificDatabase,
            "testdb", 100, true, "");
        _keysToCleanup.Add(key);
        return key;
    }

    private static string CacheFilePath(string key)
    {
        var cacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MongoLinqPadDriver", "schema-cache");
        return Path.Combine(cacheDir, $"{key}.json");
    }

    [After(Test)]
    public Task CleanupTestCacheFiles()
    {
        foreach (var key in _keysToCleanup)
        {
            var path = CacheFilePath(key);
            if (File.Exists(path))
                File.Delete(path);
        }
        _keysToCleanup.Clear();
        return Task.CompletedTask;
    }

    // ── ComputeCacheKey ──────────────────────────────────────────────────────

    [Test]
    public async Task ComputeCacheKey_SameInputs_ReturnsSameKey()
    {
        var k1 = SchemaCache.ComputeCacheKey("mongodb://localhost", DatabaseSelectionMode.SpecificDatabase, "db", 100, true, "");
        var k2 = SchemaCache.ComputeCacheKey("mongodb://localhost", DatabaseSelectionMode.SpecificDatabase, "db", 100, true, "");
        await Assert.That(k1).IsEqualTo(k2);
    }

    [Test]
    [Arguments("mongodb://host1", "mongodb://host2")]
    public async Task ComputeCacheKey_DifferentConnectionStrings_ReturnDifferentKeys(string cs1, string cs2)
    {
        var k1 = SchemaCache.ComputeCacheKey(cs1, DatabaseSelectionMode.SpecificDatabase, "db", 100, true, "");
        var k2 = SchemaCache.ComputeCacheKey(cs2, DatabaseSelectionMode.SpecificDatabase, "db", 100, true, "");
        await Assert.That(k1).IsNotEqualTo(k2);
    }

    [Test]
    public async Task ComputeCacheKey_DifferentSampleSize_ReturnsDifferentKey()
    {
        var k1 = SchemaCache.ComputeCacheKey("mongodb://localhost", DatabaseSelectionMode.SpecificDatabase, "db", 100, true, "");
        var k2 = SchemaCache.ComputeCacheKey("mongodb://localhost", DatabaseSelectionMode.SpecificDatabase, "db", 200, true, "");
        await Assert.That(k1).IsNotEqualTo(k2);
    }

    [Test]
    public async Task ComputeCacheKey_DifferentDatabaseMode_ReturnsDifferentKey()
    {
        var k1 = SchemaCache.ComputeCacheKey("mongodb://localhost", DatabaseSelectionMode.SpecificDatabase, "db", 100, true, "");
        var k2 = SchemaCache.ComputeCacheKey("mongodb://localhost", DatabaseSelectionMode.AllDatabases,    "db", 100, true, "");
        await Assert.That(k1).IsNotEqualTo(k2);
    }

    // ── TryLoad: cache misses ────────────────────────────────────────────────

    [Test]
    public async Task TryLoad_WhenTtlIsZero_ReturnsNull()
    {
        // TTL=0 means caching is disabled; must never hit disk
        var result = SchemaCache.TryLoad("any-key", 0, ["col1"]);
        await Assert.That(result).IsNull();
    }

    [Test]
    public async Task TryLoad_WhenFileDoesNotExist_ReturnsNull()
    {
        var result = SchemaCache.TryLoad("nonexistent-key-zzzzzzzz", 24, ["col1"]);
        await Assert.That(result).IsNull();
    }

    [Test]
    public async Task TryLoad_WhenCollectionsAddedSinceSave_ReturnsNull()
    {
        var key = MakeUniqueKey();
        SchemaCache.Save(key, new Dictionary<string, InferredSchema>
        {
            ["col1"] = new("col1", []),
        });

        // A new collection appeared — schema is stale
        var result = SchemaCache.TryLoad(key, 24, ["col1", "col2"]);
        await Assert.That(result).IsNull();
    }

    [Test]
    public async Task TryLoad_WhenCollectionRemovedSinceSave_ReturnsNull()
    {
        var key = MakeUniqueKey();
        SchemaCache.Save(key, new Dictionary<string, InferredSchema>
        {
            ["col1"] = new("col1", []),
            ["col2"] = new("col2", []),
        });

        // A collection was dropped — schema is stale
        var result = SchemaCache.TryLoad(key, 24, ["col1"]);
        await Assert.That(result).IsNull();
    }

    [Test]
    public async Task TryLoad_WhenCacheFileIsCorrupt_ReturnsNull()
    {
        var key = MakeUniqueKey();
        var path = CacheFilePath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{ not valid json {{{{");

        var result = SchemaCache.TryLoad(key, 24, ["col1"]);
        await Assert.That(result).IsNull();
    }

    // ── Save + TryLoad roundtrips ────────────────────────────────────────────

    [Test]
    public async Task SaveAndTryLoad_FlatScalarFields_RoundtripsCorrectly()
    {
        var key = MakeUniqueKey();
        var schemas = new Dictionary<string, InferredSchema>
        {
            ["users"] = new("users",
            [
                new InferredField("name",  typeof(string), null, false),
                new InferredField("age",   typeof(int),    null, false),
                new InferredField("score", typeof(double), null, false),
            ]),
        };

        SchemaCache.Save(key, schemas);
        var loaded = SchemaCache.TryLoad(key, 24, ["users"]);

        await Assert.That(loaded).IsNotNull();
        var fields = loaded!["users"].Fields;
        await Assert.That(fields.Count).IsEqualTo(3);
        await Assert.That(fields[0].Name).IsEqualTo("name");
        await Assert.That(fields[0].ClrType).IsEqualTo(typeof(string));
        await Assert.That(fields[1].Name).IsEqualTo("age");
        await Assert.That(fields[1].ClrType).IsEqualTo(typeof(int));
        await Assert.That(fields[2].Name).IsEqualTo("score");
        await Assert.That(fields[2].ClrType).IsEqualTo(typeof(double));
    }

    [Test]
    public async Task SaveAndTryLoad_NestedDocumentField_RoundtripsCorrectly()
    {
        var key = MakeUniqueKey();
        var schemas = new Dictionary<string, InferredSchema>
        {
            ["orders"] = new("orders",
            [
                new InferredField("address", null,
                [
                    new InferredField("street", typeof(string), null, false),
                    new InferredField("zip",    typeof(string), null, false),
                ], false),
            ]),
        };

        SchemaCache.Save(key, schemas);
        var loaded = SchemaCache.TryLoad(key, 24, ["orders"]);

        await Assert.That(loaded).IsNotNull();
        var address = loaded!["orders"].Fields[0];
        await Assert.That(address.Name).IsEqualTo("address");
        await Assert.That(address.ClrType).IsNull();
        await Assert.That(address.IsArray).IsFalse();
        await Assert.That(address.NestedFields).IsNotNull();
        await Assert.That(address.NestedFields!.Count).IsEqualTo(2);
        await Assert.That(address.NestedFields[0].Name).IsEqualTo("street");
        await Assert.That(address.NestedFields[0].ClrType).IsEqualTo(typeof(string));
    }

    [Test]
    public async Task SaveAndTryLoad_ArrayOfDocumentsField_PreservesIsArrayFlag()
    {
        var key = MakeUniqueKey();
        var schemas = new Dictionary<string, InferredSchema>
        {
            ["posts"] = new("posts",
            [
                new InferredField("tags", null,
                [
                    new InferredField("label", typeof(string), null, false),
                ], true),   // IsArray = true
            ]),
        };

        SchemaCache.Save(key, schemas);
        var loaded = SchemaCache.TryLoad(key, 24, ["posts"]);

        await Assert.That(loaded).IsNotNull();
        var tags = loaded!["posts"].Fields[0];
        await Assert.That(tags.IsArray).IsTrue();
        await Assert.That(tags.NestedFields).IsNotNull();
    }

    [Test]
    public async Task SaveAndTryLoad_AllKnownClrTypes_RoundtripCorrectly()
    {
        // Verify every type that SchemaCache knows how to serialize/deserialize
        var key = MakeUniqueKey();
        var fields = new List<InferredField>
        {
            new("f_string",   typeof(string),        null, false),
            new("f_int",      typeof(int),            null, false),
            new("f_long",     typeof(long),           null, false),
            new("f_double",   typeof(double),         null, false),
            new("f_decimal",  typeof(decimal),        null, false),
            new("f_bool",     typeof(bool),           null, false),
            new("f_datetime", typeof(DateTime),       null, false),
            new("f_object",   typeof(object),         null, false),
            new("f_bytes",    typeof(byte[]),          null, false),
            new("f_list",     typeof(List<object>),   null, false),
        };

        SchemaCache.Save(key, new Dictionary<string, InferredSchema> { ["t"] = new("t", fields) });
        var loaded = SchemaCache.TryLoad(key, 24, ["t"])!;
        var loadedFields = loaded["t"].Fields;

        foreach (var original in fields)
        {
            var match = loadedFields.Find(f => f.Name == original.Name);
            await Assert.That(match).IsNotNull();
            await Assert.That(match!.ClrType).IsEqualTo(original.ClrType);
        }
    }

    [Test]
    public async Task SaveAndTryLoad_MultipleCollections_AllPresent()
    {
        var key = MakeUniqueKey();
        var schemas = new Dictionary<string, InferredSchema>
        {
            ["alpha"] = new("alpha", [new InferredField("id", typeof(string), null, false)]),
            ["beta"]  = new("beta",  [new InferredField("ts", typeof(DateTime), null, false)]),
        };

        SchemaCache.Save(key, schemas);
        var loaded = SchemaCache.TryLoad(key, 24, ["alpha", "beta"]);

        await Assert.That(loaded).IsNotNull();
        await Assert.That(loaded!.ContainsKey("alpha")).IsTrue();
        await Assert.That(loaded.ContainsKey("beta")).IsTrue();
    }
}
