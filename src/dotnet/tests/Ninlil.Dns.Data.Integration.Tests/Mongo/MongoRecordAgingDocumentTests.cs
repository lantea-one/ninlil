using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.MongoDb.Configuration;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Mongo;

/// <summary>
///     Verifies MongoDB's aging field mappings directly with BSON, without a server.
/// </summary>
public sealed class MongoRecordAgingDocumentTests
{
    /// <summary>
    ///     A document without aging fields loads as a zone with aging disabled or a static record.
    /// </summary>
    [Fact]
    public void Deserialize_OlderDocuments_LoadsSafeAgingDefaults()
    {
        MongoClassMapRegistrar.Register();

        ZoneEntity zone = BsonSerializer.Deserialize<ZoneEntity>(new BsonDocument());
        RecordEntity record = BsonSerializer.Deserialize<RecordEntity>(new BsonDocument());

        Assert.False(zone.AgingEnabled);
        Assert.Equal(TimeSpan.FromDays(7), zone.AgingNoRefreshInterval);
        Assert.Equal(TimeSpan.FromDays(7), zone.AgingRefreshInterval);
        Assert.Null(record.DynamicRefreshedUtc);
    }

    /// <summary>
    ///     A refresh with a non-UTC offset serializes to UTC ticks, keeping 100 ns precision.
    /// </summary>
    [Fact]
    public void Serialize_OffsetTimestamp_UsesUtcTicksForIndexedComparison()
    {
        MongoClassMapRegistrar.Register();
        DateTimeOffset timestamp = new DateTimeOffset(
            2026,
            10,
            15,
            10,
            5,
            30,
            TimeSpan.FromHours(4)
        ).AddTicks(13);
        RecordEntity record = new() { DynamicRefreshedUtc = timestamp };

        BsonDocument document = record.ToBsonDocument();

        Assert.Equal(
            new BsonInt64(timestamp.UtcTicks),
            document[nameof(record.DynamicRefreshedUtc)]
        );
        DateTimeOffset reloaded = BsonSerializer
            .Deserialize<RecordEntity>(document)
            .DynamicRefreshedUtc.Value;
        Assert.Equal(timestamp, reloaded);
        Assert.Equal(TimeSpan.Zero, reloaded.Offset);
    }
}
