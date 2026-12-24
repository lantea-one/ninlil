using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Maintenance;

/// <summary>Converts existing application log timestamps to the scalar UTC ticks used by the log index.</summary>
internal static class MongoLogTimestampBackfill
{
    /// <summary>Normalizes the driver's document representation without losing sub-millisecond precision.</summary>
    public static async Task<int> RunAsync(
        NinlilDnsMongoContext context,
        CancellationToken stoppingToken
    )
    {
        context.EnsureWritable("Normalize application log timestamps");
        IMongoCollection<BsonDocument> logs = context.Database.GetCollection<BsonDocument>(
            context.Logs.CollectionNamespace.CollectionName
        );
        string field = nameof(LogEntity.TimestampUtc);
        FilterDefinition<BsonDocument> legacy = Builders<BsonDocument>.Filter.Type(
            field,
            BsonType.Document
        );
        // The driver stores local clock ticks and a signed offset in minutes. Converting the
        // DateTime member would truncate the original instant to millisecond precision.
        PipelineDefinition<BsonDocument, BsonDocument> pipeline = new[]
        {
            new BsonDocument(
                "$set",
                new BsonDocument(
                    field,
                    new BsonDocument(
                        "$subtract",
                        new BsonArray
                        {
                            $"$${field}.Ticks",
                            new BsonDocument(
                                "$multiply",
                                new BsonArray { $"$${field}.Offset", TimeSpan.TicksPerMinute }
                            ),
                        }
                    )
                )
            ),
        };
        UpdateResult result = await logs.UpdateManyAsync(
            legacy,
            Builders<BsonDocument>.Update.Pipeline(pipeline),
            cancellationToken: stoppingToken
        );
        return checked((int)result.ModifiedCount);
    }
}
