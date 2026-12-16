using MongoDB.Driver;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>
///     This class reads secure-update name claims and stages MongoDB writes in the same unit of
///     work as the DNS record changes.
/// </summary>
/// <param name="context">The context to read collections from.</param>
/// <param name="changeTracker">The change tracker to stage writes onto.</param>
public class DnsNameOwnerMongoRepository(
    NinlilDnsMongoContext context,
    MongoChangeTracker changeTracker
)
    : MongoRepositoryBase<DnsNameOwnerEntity>(context.DnsNameOwners, changeTracker),
        IDnsNameOwnerRepository
{
    /// <inheritdoc />
    public Task<DnsNameOwnerEntity> GetAsync(
        Guid zoneId,
        string name,
        CancellationToken stoppingToken = default
    )
    {
        string normalized = DnsNameOwnerEntity.NormalizeName(name);
        return Collection
            .Find(owner => owner.ZoneId == zoneId && owner.Name == normalized)
            .FirstOrDefaultAsync(stoppingToken);
    }

    /// <inheritdoc />
    public Task SetAsync(DnsNameOwnerEntity owner, CancellationToken stoppingToken = default)
    {
        stoppingToken.ThrowIfCancellationRequested();

        // Including the principal in the filter leaves the current claim untouched when it
        // matches. A different principal makes the upsert hit the unique zone/name index.
        Guid zoneId = owner.ZoneId;
        string name = owner.Name;
        string principal = owner.Principal;
        FilterDefinition<DnsNameOwnerEntity> filter = Builders<DnsNameOwnerEntity>.Filter.Where(
            candidate =>
                candidate.ZoneId == zoneId
                && candidate.Name == name
                && candidate.Principal == principal
        );
        UpdateDefinition<DnsNameOwnerEntity> update = Builders<DnsNameOwnerEntity>
            .Update.SetOnInsert(candidate => candidate.Id, owner.Id)
            .SetOnInsert(candidate => candidate.CreatedAtUtc, owner.CreatedAtUtc);
        UpdateOptions options = new() { IsUpsert = true };

        ChangeTracker.Stage(
            typeof(DnsNameOwnerEntity),
            async (session, token) =>
            {
                if (session is null)
                {
                    if (!await context.Zones.Find(zone => zone.Id == zoneId).AnyAsync(token))
                        throw new ConflictException(
                            "The zone for the DNS name claim does not exist."
                        );

                    await Collection.UpdateOneAsync(filter, update, options, token);
                }
                else
                {
                    if (
                        !await context
                            .Zones.Find(session, zone => zone.Id == zoneId)
                            .AnyAsync(token)
                    )
                        throw new ConflictException(
                            "The zone for the DNS name claim does not exist."
                        );

                    await Collection.UpdateOneAsync(session, filter, update, options, token);
                }
            }
        );
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteAsync(Guid zoneId, string name, CancellationToken stoppingToken = default)
    {
        stoppingToken.ThrowIfCancellationRequested();
        string normalized = DnsNameOwnerEntity.NormalizeName(name);
        ChangeTracker.Stage(
            typeof(DnsNameOwnerEntity),
            (session, token) =>
                Collection.DeleteOneWithSessionAsync(
                    session,
                    owner => owner.ZoneId == zoneId && owner.Name == normalized,
                    token
                )
        );
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteByZoneIdAsync(Guid zoneId, CancellationToken stoppingToken = default)
    {
        stoppingToken.ThrowIfCancellationRequested();
        StageDeleteByZoneId(Collection, ChangeTracker, zoneId);
        return Task.CompletedTask;
    }

    // MongoDB has no foreign keys. Zone removal queues the same deletion as explicit claim cleanup.
    internal static void StageDeleteByZoneId(
        IMongoCollection<DnsNameOwnerEntity> collection,
        MongoChangeTracker changeTracker,
        Guid zoneId
    ) =>
        changeTracker.Stage(
            typeof(DnsNameOwnerEntity),
            (session, token) =>
                collection.DeleteManyWithSessionAsync(
                    session,
                    owner => owner.ZoneId == zoneId,
                    token
                )
        );
}
