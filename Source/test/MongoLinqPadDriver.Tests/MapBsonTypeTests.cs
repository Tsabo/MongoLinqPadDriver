using MongoDB.Bson;
using MongoLinqPadDriver.Schema;

namespace MongoLinqPadDriver.Tests;

public class MapBsonTypeTests
{
    [Test]
    [Arguments(BsonType.String,   typeof(string))]
    [Arguments(BsonType.Int32,    typeof(int))]
    [Arguments(BsonType.Int64,    typeof(long))]
    [Arguments(BsonType.Double,   typeof(double))]
    [Arguments(BsonType.Decimal128, typeof(decimal))]
    [Arguments(BsonType.Boolean,  typeof(bool))]
    [Arguments(BsonType.DateTime, typeof(DateTime))]
    [Arguments(BsonType.ObjectId, typeof(string))]    // ObjectId surfaced as string for usability
    [Arguments(BsonType.Binary,   typeof(byte[]))]
    [Arguments(BsonType.Array,    typeof(List<object>))]
    [Arguments(BsonType.Document, typeof(object))]
    [Arguments(BsonType.Null,     typeof(object))]
    public async Task MapBsonType_KnownType_ReturnsExpectedClrType(BsonType bsonType, Type expectedClrType)
    {
        var result = SchemaInferrer.MapBsonType(bsonType);
        await Assert.That(result).IsEqualTo(expectedClrType);
    }

    [Test]
    public async Task MapBsonType_UnknownType_FallsBackToObject()
    {
        // BsonType.Undefined is not in the switch — should hit the default object case
        var result = SchemaInferrer.MapBsonType(BsonType.Undefined);
        await Assert.That(result).IsEqualTo(typeof(object));
    }

    [Test]
    public async Task MapBsonType_ObjectIdMapsToString_NotObjectId()
    {
        // Specifically verify ObjectId is surfaced as string (usability choice, easy to miss)
        var result = SchemaInferrer.MapBsonType(BsonType.ObjectId);
        await Assert.That(result).IsEqualTo(typeof(string));
        await Assert.That(result).IsNotEqualTo(typeof(MongoDB.Bson.ObjectId));
    }
}
