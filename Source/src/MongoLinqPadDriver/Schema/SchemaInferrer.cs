using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoLinqPadDriver.Schema;

/// <summary>
///     Samples documents from a MongoDB collection and infers a CLR type map
///     for each field.  Handles nested sub-documents and arrays recursively.
/// </summary>
public class SchemaInferrer(IMongoDatabase db, int sampleSize, bool inferNested)
{
    /// <summary>
    ///     Returns a dictionary of  collectionName → inferred schema.
    /// </summary>
    public Dictionary<string, InferredSchema> InferAll(IEnumerable<string> collectionNames)
    {
        var result = new Dictionary<string, InferredSchema>(StringComparer.Ordinal);
        foreach (var name in collectionNames)
        {
            try
            {
                result[name] = InferCollection(name);
            }
            catch (Exception ex)
            {
                // Don't let one bad collection kill the whole driver load.
                result[name] = InferredSchema.Empty(name, ex.Message);
            }
        }

        return result;
    }

    private InferredSchema InferCollection(string collectionName)
    {
        var col = db.GetCollection<BsonDocument>(collectionName);

        // Use $sample when collection is large; fall back to Find for small ones.
        List<BsonDocument> docs;
        try
        {
            var pipeline = new[]
            {
                new BsonDocument("$sample", new BsonDocument("size", sampleSize)),
            };
            docs = col.Aggregate<BsonDocument>(pipeline).ToList();
        }
        catch
        {
            docs = col.Find(FilterDefinition<BsonDocument>.Empty)
                .Limit(sampleSize)
                .ToList();
        }

        var rootFields = MergeFields(docs, collectionName);
        return new InferredSchema(collectionName, rootFields);
    }

    private List<InferredField> MergeFields(IEnumerable<BsonDocument> docs, string parentPath)
    {
        // Track field name → best CLR type mapping seen so far.
        var fieldMap = new Dictionary<string, FieldAccumulator>(StringComparer.Ordinal);

        foreach (var doc in docs)
        {
            foreach (var element in doc.Elements)
            {
                if (!fieldMap.TryGetValue(element.Name, out var acc))
                {
                    acc = new FieldAccumulator(element.Name);
                    fieldMap[element.Name] = acc;
                }

                acc.Observe(element.Value);
            }
        }

        var fields = new List<InferredField>();
        foreach (var acc in fieldMap.Values)
        {
            if (inferNested && acc is { IsAlwaysDocument: true, NestedDocuments.Count: > 0 })
            {
                // Recurse into nested documents.
                var nestedFields = MergeFields(acc.NestedDocuments, $"{parentPath}.{acc.Name}");
                fields.Add(new InferredField(acc.Name, null, nestedFields, false));
            }
            else if (inferNested && acc is { IsAlwaysArray: true, ArrayElements.Count: > 0 })
            {
                // Try to see if array elements are all docs.
                var elementDocs = acc.ArrayElements
                    .OfType<BsonDocument>()
                    .ToList();

                if (elementDocs.Count > 0 && elementDocs.Count == acc.ArrayElements.Count)
                {
                    var nestedFields = MergeFields(elementDocs, $"{parentPath}.{acc.Name}[]");
                    fields.Add(new InferredField(acc.Name, null, nestedFields, true));
                }
                else
                    fields.Add(new InferredField(acc.Name, typeof(List<object>), null, false));
            }
            else
                fields.Add(new InferredField(acc.Name, acc.ResolvedClrType, null, false));
        }

        return fields;
    }

    public static Type MapBsonType(BsonType type) => type switch
    {
        BsonType.String => typeof(string),
        BsonType.Int32 => typeof(int),
        BsonType.Int64 => typeof(long),
        BsonType.Double => typeof(double),
        BsonType.Decimal128 => typeof(decimal),
        BsonType.Boolean => typeof(bool),
        BsonType.DateTime => typeof(DateTime),
        BsonType.ObjectId => typeof(string), // surface as string for usability
        BsonType.Array => typeof(List<object>),
        BsonType.Document => typeof(object),
        BsonType.Null => typeof(object),
        BsonType.Binary => typeof(byte[]),
        var _ => typeof(object),
    };
}