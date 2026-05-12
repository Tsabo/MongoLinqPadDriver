namespace MongoLinqPadDriver.Schema;

/// <summary>Inferred schema for one collection.</summary>
public record InferredSchema(string CollectionName, List<InferredField> Fields)
{
    public string? Error { get; init; }

    public static InferredSchema Empty(string name, string error) =>
        new(name, []) { Error = error };
}
