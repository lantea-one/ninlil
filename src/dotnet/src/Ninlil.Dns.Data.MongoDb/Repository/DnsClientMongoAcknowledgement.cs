using MongoDB.Driver;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>Atomically acknowledges a client in MongoDB.</summary>
public sealed class DnsClientMongoAcknowledgement(
    NinlilDnsMongoContext context,
    IEntityChangeNotifier notifier
) : IDnsClientAcknowledgement
{
    /// <inheritdoc />
    public async Task AcknowledgeAsync(Guid id, CancellationToken stoppingToken = default)
    {
        context.EnsureWritable("Acknowledging a client");
        UpdateResult result = await context.DnsClients.UpdateOneAsync(
            client => client.Id == id && !client.IsAcknowledged,
            Builders<DnsClientEntity>
                .Update.Set(client => client.IsAcknowledged, true)
                .Set(client => client.UpdatedAtUtc, DateTimeOffset.UtcNow),
            cancellationToken: stoppingToken
        );
        if (result.ModifiedCount > 0)
            notifier.NotifyChanged([typeof(DnsClientEntity)]);
    }
}
