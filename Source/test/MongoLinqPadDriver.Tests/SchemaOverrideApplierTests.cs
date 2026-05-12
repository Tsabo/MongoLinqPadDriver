using System.IO;
using MongoLinqPadDriver.Schema;

namespace MongoLinqPadDriver.Tests;

public class SchemaOverrideApplierTests
{
    private readonly List<string> _tempFiles = [];

    [After(Test)]
    public void CleanupTempFiles()
    {
        foreach (var f in _tempFiles.Where(File.Exists))
            File.Delete(f);
        _tempFiles.Clear();
    }

    private string WriteTempJson(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"schema_override_test_{Guid.NewGuid()}.json");
        File.WriteAllText(path, content);
        _tempFiles.Add(path);
        return path;
    }

    private static Dictionary<string, InferredSchema> MakeSchemas(string colName, List<InferredField> fields)
        => new(StringComparer.Ordinal) { [colName] = new InferredSchema(colName, fields) };

    // ── No-op paths ──────────────────────────────────────────────────────────

    [Test]
    public async Task Apply_WhenPathIsNull_ReturnsOriginalSchemas()
    {
        var schemas = MakeSchemas("users", [new InferredField("name", typeof(string), null, false)]);
        var result = SchemaOverrideApplier.Apply(schemas, null);
        await Assert.That(result).IsEqualTo(schemas);
    }

    [Test]
    public async Task Apply_WhenPathIsEmpty_ReturnsOriginalSchemas()
    {
        var schemas = MakeSchemas("users", [new InferredField("name", typeof(string), null, false)]);
        var result = SchemaOverrideApplier.Apply(schemas, "   ");
        await Assert.That(result).IsEqualTo(schemas);
    }

    [Test]
    public async Task Apply_WhenFileDoesNotExist_ReturnsOriginalSchemas()
    {
        var schemas = MakeSchemas("users", [new InferredField("name", typeof(string), null, false)]);
        var result = SchemaOverrideApplier.Apply(schemas, @"C:\does\not\exist_zzz.json");
        await Assert.That(result).IsEqualTo(schemas);
    }

    [Test]
    public async Task Apply_WhenJsonIsMalformed_ReturnsOriginalSchemas()
    {
        var schemas = MakeSchemas("users", [new InferredField("name", typeof(string), null, false)]);
        var path = WriteTempJson("{not valid json!!!");
        var result = SchemaOverrideApplier.Apply(schemas, path);
        await Assert.That(result).IsEqualTo(schemas);
    }

    // ── Type overrides ───────────────────────────────────────────────────────

    [Test]
    public async Task Apply_TypeOverride_ChangesFieldClrType()
    {
        var schemas = MakeSchemas("users", [new InferredField("status", typeof(object), null, false)]);
        var path = WriteTempJson("""{"users": {"status": "string"}}""");

        var result = SchemaOverrideApplier.Apply(schemas, path);

        var field = result["users"].Fields.Single(f => f.Name == "status");
        await Assert.That(field.ClrType).IsEqualTo(typeof(string));
    }

    [Test]
    public async Task Apply_AllSupportedTypeNames_ParseCorrectly()
    {
        var schemas = MakeSchemas("c", [new InferredField("f", typeof(object), null, false)]);

        async Task Check(string typeName, Type expectedType)
        {
            var path = WriteTempJson("{\"c\": {\"f\": \"" + typeName + "\"}}");
            var result = SchemaOverrideApplier.Apply(schemas, path);
            var field = result["c"].Fields.Single(f => f.Name == "f");
            await Assert.That(field.ClrType).IsEqualTo(expectedType);
        }

        await Check("string",       typeof(string));
        await Check("int",          typeof(int));
        await Check("long",         typeof(long));
        await Check("double",       typeof(double));
        await Check("decimal",      typeof(decimal));
        await Check("bool",         typeof(bool));
        await Check("DateTime",     typeof(DateTime));
        await Check("Guid",         typeof(Guid));
        await Check("byte[]",       typeof(byte[]));
        await Check("List<object>", typeof(List<object>));
        await Check("object",       typeof(object));
    }

    [Test]
    public async Task Apply_UnknownTypeName_FallsBackToObject()
    {
        var schemas = MakeSchemas("users", [new InferredField("x", typeof(string), null, false)]);
        var path = WriteTempJson("""{"users": {"x": "SomeFutureType"}}""");

        var result = SchemaOverrideApplier.Apply(schemas, path);
        var field = result["users"].Fields.Single(f => f.Name == "x");
        await Assert.That(field.ClrType).IsEqualTo(typeof(object));
    }

    // ── Dot-notation for nested fields ───────────────────────────────────────

    [Test]
    public async Task Apply_DotNotation_OverridesNestedFieldType()
    {
        var schemas = MakeSchemas("orders", [
            new InferredField("address", null, [
                new InferredField("zip", typeof(object), null, false),
            ], false),
        ]);
        var path = WriteTempJson("""{"orders": {"address.zip": "string"}}""");

        var result = SchemaOverrideApplier.Apply(schemas, path);

        var addressField = result["orders"].Fields.Single(f => f.Name == "address");
        var zipField = addressField.NestedFields!.Single(f => f.Name == "zip");
        await Assert.That(zipField.ClrType).IsEqualTo(typeof(string));
    }

    [Test]
    public async Task Apply_DotNotation_UnknownNestedField_IsSkipped()
    {
        var schemas = MakeSchemas("orders", [
            new InferredField("address", null, [
                new InferredField("zip", typeof(object), null, false),
            ], false),
        ]);
        var path = WriteTempJson("""{"orders": {"address.nonexistent": "string"}}""");

        // Must not throw; schema stays unchanged
        var result = SchemaOverrideApplier.Apply(schemas, path);
        var addressField = result["orders"].Fields.Single(f => f.Name == "address");
        await Assert.That(addressField.NestedFields!.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Apply_DotNotation_OnFlatField_IsSkipped()
    {
        // "name" has no nested fields — attempting a deep override should be a no-op
        var schemas = MakeSchemas("users", [new InferredField("name", typeof(string), null, false)]);
        var path = WriteTempJson("""{"users": {"name.sub": "int"}}""");

        var result = SchemaOverrideApplier.Apply(schemas, path);
        var field = result["users"].Fields.Single(f => f.Name == "name");
        await Assert.That(field.ClrType).IsEqualTo(typeof(string));
    }

    // ── __add key ────────────────────────────────────────────────────────────

    [Test]
    public async Task Apply_AddKey_AddsNewFieldToCollection()
    {
        var schemas = MakeSchemas("users", [new InferredField("name", typeof(string), null, false)]);
        var path = WriteTempJson("""{"users": {"__add": {"sparseField": "int"}}}""");

        var result = SchemaOverrideApplier.Apply(schemas, path);

        var fields = result["users"].Fields;
        await Assert.That(fields.Count).IsEqualTo(2);
        var sparse = fields.Single(f => f.Name == "sparseField");
        await Assert.That(sparse.ClrType).IsEqualTo(typeof(int));
    }

    [Test]
    public async Task Apply_AddKey_ReplacesExistingFieldWithSameName()
    {
        var schemas = MakeSchemas("users", [new InferredField("age", typeof(object), null, false)]);
        var path = WriteTempJson("""{"users": {"__add": {"age": "int"}}}""");

        var result = SchemaOverrideApplier.Apply(schemas, path);

        var fields = result["users"].Fields;
        await Assert.That(fields.Count).IsEqualTo(1);
        await Assert.That(fields[0].ClrType).IsEqualTo(typeof(int));
    }

    // ── Unknown collection / field ────────────────────────────────────────────

    [Test]
    public async Task Apply_UnknownCollection_IsSkipped()
    {
        var schemas = MakeSchemas("users", [new InferredField("name", typeof(string), null, false)]);
        var path = WriteTempJson("""{"nonexistent": {"name": "int"}}""");

        var result = SchemaOverrideApplier.Apply(schemas, path);

        // users schema must be unchanged
        var field = result["users"].Fields.Single(f => f.Name == "name");
        await Assert.That(field.ClrType).IsEqualTo(typeof(string));
    }

    [Test]
    public async Task Apply_UnknownRootField_IsSkipped()
    {
        var schemas = MakeSchemas("users", [new InferredField("name", typeof(string), null, false)]);
        var path = WriteTempJson("""{"users": {"nonexistent": "int"}}""");

        var result = SchemaOverrideApplier.Apply(schemas, path);

        await Assert.That(result["users"].Fields.Count).IsEqualTo(1);
    }

    // ── Combining overrides and __add ─────────────────────────────────────────

    [Test]
    public async Task Apply_OverrideAndAdd_BothApply()
    {
        var schemas = MakeSchemas("products", [
            new InferredField("price", typeof(object), null, false),
        ]);
        var path = WriteTempJson("""
            {
              "products": {
                "price": "decimal",
                "__add": { "sku": "string" }
              }
            }
            """);

        var result = SchemaOverrideApplier.Apply(schemas, path);

        var fields = result["products"].Fields;
        await Assert.That(fields.Count).IsEqualTo(2);
        await Assert.That(fields.Single(f => f.Name == "price").ClrType).IsEqualTo(typeof(decimal));
        await Assert.That(fields.Single(f => f.Name == "sku").ClrType).IsEqualTo(typeof(string));
    }
}
