using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>
///     Removes stale discovered clients in a transaction where supported. On a standalone
///     server the conditional parent delete still prevents removing an acknowledged device's links.
/// </summary>
public sealed class DiscoveredClientMongoPruner(
    NinlilDnsMongoContext context,
    IMongoClient client,
    MongoTransactionSupport transactions
) : IDiscoveredClientPruner
{
    // Only standalone servers need a durable record of links that may outlive a deleted
    // parent. Use one marker per attempt so competing workers never clear each other's work.
    private IMongoCollection<BsonDocument> Pending =>
        context.Database.GetCollection<BsonDocument>("NinlilDnsPendingClientCleanup");

    /// <inheritdoc />
    public async Task<bool> RecoverAsync(CancellationToken stoppingToken = default)
    {
        context.EnsureWritable("Finishing discovered client cleanup");
        // Give an in-flight delete time to finish before inspecting its marker.
        ObjectId before = ObjectId.GenerateNewId(DateTime.UtcNow.AddMinutes(-5));
        List<BsonDocument> pending = await Pending
            .Find(Builders<BsonDocument>.Filter.Lt("_id", before))
            .Sort(Builders<BsonDocument>.Sort.Ascending("_id"))
            .Limit(128)
            .ToListAsync(stoppingToken);
        bool changed = false;
        foreach (BsonDocument marker in pending)
        {
            Guid id = Guid.Parse(marker["ClientId"].AsString);
            // An interrupted attempt may have stopped before the conditional parent delete.
            // Never remove links from a surviving device, even if it was once a candidate.
            if (!await context.DnsClients.Find(device => device.Id == id).AnyAsync(stoppingToken))
            {
                await RemoveLinksAsync(id, null, stoppingToken);
                changed = true;
            }
            await ClearMarkerAsync(marker["_id"].AsObjectId, stoppingToken);
        }
        return changed;
    }

    private Task ClearMarkerAsync(ObjectId marker, CancellationToken stoppingToken) =>
        Pending.DeleteOneAsync(Builders<BsonDocument>.Filter.Eq("_id", marker), stoppingToken);

    /// <inheritdoc />
    public async Task<bool> TryDeleteAsync(
        Guid id,
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    )
    {
        context.EnsureWritable("Pruning a discovered client");
        if (!await transactions.DetectAsync(stoppingToken))
            return await DeleteAsync(null, stoppingToken);

        using IClientSessionHandle session = await client.StartSessionAsync(
            cancellationToken: stoppingToken
        );
        return await session.WithTransactionAsync(DeleteAsync, cancellationToken: stoppingToken);

        async Task<bool> DeleteAsync(IClientSessionHandle transaction, CancellationToken token)
        {
            FilterDefinition<DnsClientAddressEntity> addresses =
                Builders<DnsClientAddressEntity>.Filter.Eq(address => address.ClientId, id);
            List<DnsClientAddressEntity> sightings = await (
                transaction is null
                    ? context.DnsClientAddresses.Find(addresses)
                    : context.DnsClientAddresses.Find(transaction, addresses)
            ).ToListAsync(token);
            if (
                sightings.Max(address => address.LastSeenUtc) is not { } newest
                || newest >= cutoffUtc
            )
                return false;

            FilterDefinition<DnsClientEntity> filter = Builders<DnsClientEntity>.Filter.Where(
                device =>
                    device.Id == id
                    && device.Origin == DnsClientOriginEnum.Discovered
                    && !device.IsAcknowledged
            );
            ObjectId marker = ObjectId.Empty;
            if (transaction is null)
            {
                marker = ObjectId.GenerateNewId();
                await Pending.InsertOneAsync(
                    new BsonDocument { { "_id", marker }, { "ClientId", id.ToString() } },
                    cancellationToken: token
                );
            }

            DeleteResult deleted = transaction is null
                ? await context.DnsClients.DeleteOneAsync(filter, token)
                : await context.DnsClients.DeleteOneAsync(
                    transaction,
                    filter,
                    cancellationToken: token
                );
            if (deleted.DeletedCount != 0)
                await RemoveLinksAsync(id, transaction, token);
            if (transaction is null)
                await ClearMarkerAsync(marker, token);
            return deleted.DeletedCount != 0;
        }
    }

    private async Task RemoveLinksAsync(
        Guid id,
        IClientSessionHandle transaction,
        CancellationToken stoppingToken
    )
    {
        await context.DnsClientAddresses.DeleteManyWithSessionAsync(
            transaction,
            address => address.ClientId == id,
            stoppingToken
        );
        await context.DnsClientSchedules.DeleteManyWithSessionAsync(
            transaction,
            schedule => schedule.ClientId == id,
            stoppingToken
        );
        await context.DnsClientListAssignments.DeleteManyWithSessionAsync(
            transaction,
            assignment => assignment.ClientId == id,
            stoppingToken
        );
        await context.DnsRewrites.DeleteManyWithSessionAsync(
            transaction,
            rewrite => rewrite.ClientId == id,
            stoppingToken
        );
    }
}
