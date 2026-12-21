using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>
///     This class implements <see cref="IDnsClientAddressRepository" /> against MongoDB.
/// </summary>
/// <param name="context">The context to read collections from.</param>
/// <param name="changeTracker">The change tracker to stage writes onto.</param>
public class DnsClientAddressMongoRepository(
    NinlilDnsMongoContext context,
    MongoChangeTracker changeTracker
)
    : MongoRepositoryBase<DnsClientAddressEntity>(context.DnsClientAddresses, changeTracker),
        IDnsClientAddressRepository
{
    /// <summary>The indexed UTC millisecond member of the BSON date-time offset.</summary>
    internal const string LastSeenUtcDateField =
        nameof(DnsClientAddressEntity.LastSeenUtc) + ".DateTime";

    /// <inheritdoc />
    public async Task<IReadOnlyList<DnsClientAddressEntity>> ListLastSeenBetweenAsync(
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        CancellationToken stoppingToken = default
    )
    {
        var filter = Builders<DnsClientAddressEntity>.Filter;
        // The indexed date narrows the candidates to the UTC milliseconds touching the window.
        // BSON stores full ticks in local time, so the exact comparison subtracts the offset.
        string lastSeen = "$" + nameof(DnsClientAddressEntity.LastSeenUtc);
        BsonDocument utcTicks = new(
            "$subtract",
            new BsonArray
            {
                lastSeen + ".Ticks",
                new BsonDocument(
                    "$multiply",
                    new BsonArray { lastSeen + ".Offset", TimeSpan.TicksPerMinute }
                ),
            }
        );
        BsonDocument exactRange = new(
            "$expr",
            new BsonDocument(
                "$and",
                new BsonArray
                {
                    new BsonDocument("$gte", new BsonArray { utcTicks, fromInclusive.UtcTicks }),
                    new BsonDocument("$lt", new BsonArray { utcTicks, toExclusive.UtcTicks }),
                }
            )
        );

        return await Collection
            .Find(
                filter.Gte(
                    LastSeenUtcDateField,
                    new BsonDateTime(fromInclusive.ToUnixTimeMilliseconds())
                )
                    & filter.Lte(
                        LastSeenUtcDateField,
                        new BsonDateTime(toExclusive.ToUnixTimeMilliseconds())
                    )
                    & exactRange
            )
            .ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public Task<DnsClientAddressEntity> GetByIdentifierAsync(
        string clientIdentifier,
        InternetProtocolVersionEnum protocolVersion,
        CancellationToken stoppingToken = default
    ) =>
        Collection
            .Find(address =>
                address.ClientIdentifier == clientIdentifier
                && address.ProtocolVersion == protocolVersion
            )
            .FirstOrDefaultAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<DnsClientAddressEntity>> ListByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) => await Collection.Find(address => address.ClientId == clientId).ToListAsync(stoppingToken);

    /// <inheritdoc />
    /// <remarks>
    ///     This runs one <c>$in</c> filter on <c>ClientId</c>, which the <c>ClientId</c> index
    ///     serves (<see cref="Maintenance.MongoIndexCatalog" />).
    /// </remarks>
    public async Task<IReadOnlyList<DnsClientAddressEntity>> ListByClientIdsAsync(
        IReadOnlyCollection<Guid> clientIds,
        CancellationToken stoppingToken = default
    )
    {
        if (clientIds.Count == 0)
            return [];

        return await Collection
            .Find(
                Builders<DnsClientAddressEntity>.Filter.In(address => address.ClientId, clientIds)
            )
            .ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DnsClientAddressEntity>> SearchByClientIdAsync(
        Guid clientId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        await Collection
            .Find(address => address.ClientId == clientId)
            .SortBy(address => address.CreatedAtUtc)
            .Skip(skip)
            .Limit(take)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<int> CountByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) =>
        (int)
            await Collection.CountDocumentsAsync(
                address => address.ClientId == clientId,
                cancellationToken: stoppingToken
            );
}
