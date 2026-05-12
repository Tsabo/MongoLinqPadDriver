using System.IO;
using System.Text.Json;

namespace MongoLinqPadDriver.Schema;

/// <summary>
/// Applies field-level overrides from a JSON sidecar file to an already-inferred schema.
/// Overrides run after inference and before caching, so the cache reflects the final shape.
///
/// JSON format:
/// {
///   "collectionName": {
///     "fieldName":        "string",          // override type of a root field
///     "nested.fieldName": "int",             // override type of a nested field (dot-path)
///     "__add": {
///       "sparseName": "DateTime"             // add a field that sampling missed
///     }
///   }
/// }
///
/// Supported type names: string, int, long, double, decimal, bool, DateTime, Guid,
///                       byte[], List&lt;object&gt;, object
/// </summary>
internal static class SchemaOverrideApplier
{
    public static Dictionary<string, InferredSchema> Apply(
        Dictionary<string, InferredSchema> schemas,
        string? overridesPath)
    {
        if (string.IsNullOrWhiteSpace(overridesPath) || !File.Exists(overridesPath))
            return schemas;

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(File.ReadAllText(overridesPath));
        }
        catch
        {
            return schemas;
        }

        using (doc)
        {
            var result = new Dictionary<string, InferredSchema>(schemas, StringComparer.Ordinal);

            foreach (var colProp in doc.RootElement.EnumerateObject())
            {
                if (!result.TryGetValue(colProp.Name, out var schema))
                    continue;

                var fields = new List<InferredField>(schema.Fields);

                foreach (var entry in colProp.Value.EnumerateObject())
                {
                    if (entry.Name == "__add")
                    {
                        if (entry.Value.ValueKind != JsonValueKind.Object)
                            continue;

                        foreach (var addProp in entry.Value.EnumerateObject())
                        {
                            if (addProp.Value.ValueKind != JsonValueKind.String)
                                continue;

                            var addType = ParseType(addProp.Value.GetString());
                            fields.RemoveAll(f => f.Name == addProp.Name);
                            fields.Add(new InferredField(addProp.Name, addType, null, false));
                        }
                    }
                    else
                    {
                        if (entry.Value.ValueKind != JsonValueKind.String)
                            continue;

                        var type = ParseType(entry.Value.GetString());
                        ApplyDotPath(fields, entry.Name.Split('.'), type);
                    }
                }

                result[colProp.Name] = schema with { Fields = fields };
            }

            return result;
        }
    }

    private static void ApplyDotPath(List<InferredField> fields, string[] path, Type type)
    {
        var idx = fields.FindIndex(f => f.Name == path[0]);
        if (idx < 0)
            return;

        if (path.Length == 1)
        {
            fields[idx] = fields[idx] with { ClrType = type, NestedFields = null };
            return;
        }

        var nested = fields[idx].NestedFields;
        if (nested is null)
            return;

        var nestedCopy = new List<InferredField>(nested);
        ApplyDotPath(nestedCopy, path[1..], type);
        fields[idx] = fields[idx] with { NestedFields = nestedCopy };
    }

    private static Type ParseType(string? typeName) => typeName switch
    {
        "string"       => typeof(string),
        "int"          => typeof(int),
        "long"         => typeof(long),
        "double"       => typeof(double),
        "decimal"      => typeof(decimal),
        "bool"         => typeof(bool),
        "DateTime"     => typeof(DateTime),
        "Guid"         => typeof(Guid),
        "byte[]"       => typeof(byte[]),
        "List<object>" => typeof(List<object>),
        _              => typeof(object),
    };
}
