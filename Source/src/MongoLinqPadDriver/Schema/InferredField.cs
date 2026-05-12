namespace MongoLinqPadDriver.Schema;

/// <summary>One field within an inferred schema.</summary>
public record InferredField(
    string Name,
    Type? ClrType, // null when this is a nested object type
    List<InferredField>? NestedFields, // non-null when ClrType is null
    bool IsArray);
