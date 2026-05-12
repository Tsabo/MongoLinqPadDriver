using MongoDB.Bson;

namespace MongoLinqPadDriver.Schema;

/// <summary>
/// Accumulates observations of a single field across multiple documents
/// to resolve the best CLR type for it.
/// </summary>
internal class FieldAccumulator(string name)
{
    private readonly HashSet<BsonType> _observedTypes = [];
    private int _nullCount;

    public string Name { get; } = name;
    public List<BsonDocument> NestedDocuments { get; } = [];
    public List<BsonValue> ArrayElements { get; } = [];

    public bool IsAlwaysDocument =>
        _observedTypes.All(p => p is BsonType.Document or BsonType.Null or BsonType.Undefined);

    public bool IsAlwaysArray =>
        _observedTypes.All(p => p is BsonType.Array or BsonType.Null or BsonType.Undefined);

    /// <summary>
    /// Best-effort CLR type.  Prefers the dominant non-null type; falls back
    /// to object when mixed types are observed.
    /// </summary>
    public Type ResolvedClrType
    {
        get
        {
            var nonNull = _observedTypes
                .Where(p => p is not BsonType.Null and not BsonType.Undefined)
                .ToList();

            if (nonNull.Count == 0)
                return typeof(object);

            if (nonNull.Count == 1)
                return SchemaInferrer.MapBsonType(nonNull[0]);

            // Mixed types — use object and let the user cast.
            return typeof(object);
        }
    }

    public void Observe(BsonValue value)
    {
        _observedTypes.Add(value.BsonType);

        switch (value.BsonType)
        {
            case BsonType.Null or BsonType.Undefined:
                _nullCount++;
                break;
            case BsonType.Document:
                NestedDocuments.Add(value.AsBsonDocument);
                break;
            case BsonType.Array:
            {
                foreach (var el in value.AsBsonArray)
                    ArrayElements.Add(el);

                break;
            }
        }
    }
}
