using MongoDB.Bson;
using MongoLinqPadDriver.Schema;

namespace MongoLinqPadDriver.Tests;

public class FieldAccumulatorTests
{
    [Test]
    public async Task ResolvedClrType_WithNoObservations_ReturnsObject()
    {
        var acc = new FieldAccumulator("field");
        await Assert.That(acc.ResolvedClrType).IsEqualTo(typeof(object));
    }

    [Test]
    public async Task ResolvedClrType_WithOnlyNulls_ReturnsObject()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(BsonNull.Value);
        acc.Observe(BsonNull.Value);
        await Assert.That(acc.ResolvedClrType).IsEqualTo(typeof(object));
    }

    [Test]
    public async Task ResolvedClrType_WithSingleStringType_ReturnsString()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonString("hello"));
        acc.Observe(new BsonString("world"));
        await Assert.That(acc.ResolvedClrType).IsEqualTo(typeof(string));
    }

    [Test]
    public async Task ResolvedClrType_WithNullThenString_ReturnsString()
    {
        // Nulls should not override a real type — the field is sometimes present
        var acc = new FieldAccumulator("field");
        acc.Observe(BsonNull.Value);
        acc.Observe(new BsonString("hello"));
        acc.Observe(BsonNull.Value);
        await Assert.That(acc.ResolvedClrType).IsEqualTo(typeof(string));
    }

    [Test]
    public async Task ResolvedClrType_WithMixedNonNullTypes_ReturnsObject()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonString("hello"));
        acc.Observe(new BsonInt32(42));
        await Assert.That(acc.ResolvedClrType).IsEqualTo(typeof(object));
    }

    [Test]
    [Arguments(typeof(int))]
    [Arguments(typeof(long))]
    [Arguments(typeof(double))]
    [Arguments(typeof(bool))]
    [Arguments(typeof(DateTime))]
    public async Task ResolvedClrType_WithSingleValueType_ReturnsExpectedType(Type expectedType)
    {
        var acc = new FieldAccumulator("field");
        BsonValue value = expectedType switch
        {
            _ when expectedType == typeof(int)      => new BsonInt32(1),
            _ when expectedType == typeof(long)     => new BsonInt64(1L),
            _ when expectedType == typeof(double)   => new BsonDouble(1.0),
            _ when expectedType == typeof(bool)     => BsonBoolean.True,
            _ when expectedType == typeof(DateTime) => new BsonDateTime(DateTime.UtcNow),
            _                                       => throw new ArgumentException($"Unmapped: {expectedType}"),
        };
        acc.Observe(value);
        await Assert.That(acc.ResolvedClrType).IsEqualTo(expectedType);
    }

    [Test]
    public async Task IsAlwaysDocument_WhenOnlyDocumentsObserved_ReturnsTrue()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonDocument("a", 1));
        acc.Observe(new BsonDocument("b", 2));
        await Assert.That(acc.IsAlwaysDocument).IsTrue();
    }

    [Test]
    public async Task IsAlwaysDocument_WhenDocumentsAndNullsObserved_ReturnsTrue()
    {
        // Sparse fields that are sometimes null but always a doc when present
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonDocument("a", 1));
        acc.Observe(BsonNull.Value);
        await Assert.That(acc.IsAlwaysDocument).IsTrue();
    }

    [Test]
    public async Task IsAlwaysDocument_WhenDocumentAndStringObserved_ReturnsFalse()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonDocument("a", 1));
        acc.Observe(new BsonString("oops"));
        await Assert.That(acc.IsAlwaysDocument).IsFalse();
    }

    [Test]
    public async Task IsAlwaysArray_WhenOnlyArraysObserved_ReturnsTrue()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonArray { 1, 2, 3 });
        await Assert.That(acc.IsAlwaysArray).IsTrue();
    }

    [Test]
    public async Task IsAlwaysArray_WhenArraysAndNullsObserved_ReturnsTrue()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonArray { 1 });
        acc.Observe(BsonNull.Value);
        await Assert.That(acc.IsAlwaysArray).IsTrue();
    }

    [Test]
    public async Task IsAlwaysArray_WhenArrayAndStringObserved_ReturnsFalse()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonArray { 1 });
        acc.Observe(new BsonString("x"));
        await Assert.That(acc.IsAlwaysArray).IsFalse();
    }

    [Test]
    public async Task NestedDocuments_PopulatedForEachDocumentObserved()
    {
        var acc = new FieldAccumulator("field");
        var doc1 = new BsonDocument("x", 1);
        var doc2 = new BsonDocument("y", 2);
        acc.Observe(doc1);
        acc.Observe(doc2);
        await Assert.That(acc.NestedDocuments.Count).IsEqualTo(2);
        await Assert.That(acc.NestedDocuments[0]).IsEqualTo(doc1);
        await Assert.That(acc.NestedDocuments[1]).IsEqualTo(doc2);
    }

    [Test]
    public async Task NestedDocuments_EmptyWhenNoDocumentsObserved()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonString("hello"));
        acc.Observe(BsonNull.Value);
        await Assert.That(acc.NestedDocuments.Count).IsEqualTo(0);
    }

    [Test]
    public async Task ArrayElements_CollectsAllElementsAcrossMultipleArrays()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonArray { 1, 2 });
        acc.Observe(new BsonArray { 3 });
        await Assert.That(acc.ArrayElements.Count).IsEqualTo(3);
    }

    [Test]
    public async Task ArrayElements_EmptyWhenNoArraysObserved()
    {
        var acc = new FieldAccumulator("field");
        acc.Observe(new BsonString("hello"));
        await Assert.That(acc.ArrayElements.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Name_ReturnsValuePassedToConstructor()
    {
        var acc = new FieldAccumulator("myField");
        await Assert.That(acc.Name).IsEqualTo("myField");
    }
}
