using MongoDB.Driver;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Maintenance;

/// <summary>Marks existing devices acknowledged without altering devices that already carry the flag.</summary>
internal static class DnsClientAcknowledgementBackfill
{
    /// <summary>Sets acknowledgement on documents without it and returns the number changed.</summary>
    public static async Task<int> RunAsync(
        NinlilDnsMongoContext context,
        CancellationToken stoppingToken
    )
    {
        UpdateResult result = await context.DnsClients.UpdateManyAsync(
            Builders<DnsClientEntity>.Filter.Exists(client => client.IsAcknowledged, false),
            Builders<DnsClientEntity>.Update.Set(client => client.IsAcknowledged, true),
            cancellationToken: stoppingToken
        );
        return checked((int)result.ModifiedCount);
    }
}
