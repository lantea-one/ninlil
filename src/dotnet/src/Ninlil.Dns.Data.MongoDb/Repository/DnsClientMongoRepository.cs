using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>
///     This class implements <see cref="IDnsClientRepository" /> against MongoDB.
/// </summary>
/// <param name="context">The context to read collections from.</param>
/// <param name="changeTracker">The change tracker to stage writes onto.</param>
public class DnsClientMongoRepository(
    NinlilDnsMongoContext context,
    MongoChangeTracker changeTracker
) : MongoRepositoryBase<DnsClientEntity>(context.DnsClients, changeTracker), IDnsClientRepository
{
    /// <inheritdoc />
    public override void Update(DnsClientEntity entity)
    {
        ChangeTracker.Stage(
            typeof(DnsClientEntity),
            async (session, stoppingToken) =>
            {
                // Use the mapped fields so a stale edit cannot replace the acknowledgement flag.
                BsonDocument fields = entity.ToBsonDocument();
                BsonClassMap map = BsonClassMap.LookupClassMap(typeof(DnsClientEntity));
                fields.Remove(map.IdMemberMap.ElementName);
                fields.Remove(map.GetMemberMap(nameof(DnsClientEntity.IsAcknowledged)).ElementName);
                UpdateDefinition<DnsClientEntity> update = new BsonDocument("$set", fields);
                if (session is null)
                    await Collection.UpdateOneAsync(
                        client => client.Id == entity.Id,
                        update,
                        cancellationToken: stoppingToken
                    );
                else
                    await Collection.UpdateOneAsync(
                        session,
                        client => client.Id == entity.Id,
                        update,
                        cancellationToken: stoppingToken
                    );
            }
        );
    }

    /// <inheritdoc />
    public async Task<DnsClientEntity> GetByClientIdentifierAsync(
        string clientIdentifier,
        InternetProtocolVersionEnum protocolVersion,
        CancellationToken stoppingToken = default
    )
    {
        // A find has no join, so this takes two steps: find the address row for the
        // identifier, then load its device by id.
        DnsClientAddressEntity address = await context
            .DnsClientAddresses.Find(candidate =>
                candidate.ClientIdentifier == clientIdentifier
                && candidate.ProtocolVersion == protocolVersion
            )
            .FirstOrDefaultAsync(stoppingToken);

        if (address is null)
            return null;

        return await Collection
            .Find(client => client.Id == address.ClientId)
            .FirstOrDefaultAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DnsClientEntity>> SearchAsync(
        DnsClientSearchCriteria criteria,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    )
    {
        criteria ??= DnsClientSearchCriteria.All;
        FilterDefinition<DnsClientEntity> filter = await BuildFilterAsync(criteria, stoppingToken);

        // Creation order needs only the client document.
        if (criteria.SortOrder == DnsClientSortOrderEnum.Created)
            return await Collection
                .Find(filter)
                .SortBy(client => client.CreatedAtUtc)
                .ThenBy(client => client.Id)
                .Skip(skip)
                .Limit(take)
                .ToListAsync(stoppingToken);

        // The other orderings need a computed sort key, so they run as an aggregation: match,
        // add the key, sort, page, then drop the helper fields so they are not transferred.
        IAggregateFluent<BsonDocument> pipeline = Collection
            .Aggregate()
            .Match(filter)
            .As<BsonDocument>();
        BsonDocument sort;

        if (criteria.SortOrder == DnsClientSortOrderEnum.LastSeen)
        {
            // Join the client's address rows and take the latest sighting. The driver stores a
            // DateTimeOffset as a {DateTime, Ticks, Offset} sub-document and every value written is
            // UTC, so the Ticks number orders sightings without comparing sub-documents. $max skips
            // missing sightings, so a never-seen client's key is null.
            BsonDocument lastSeenStage = new(
                "$addFields",
                new BsonDocument(
                    LastSeenTicksField,
                    new BsonDocument("$max", "$" + AddressesField + ".LastSeenUtc.Ticks")
                )
            );

            pipeline = pipeline
                .AppendStage<BsonDocument>(
                    new BsonDocument(
                        "$lookup",
                        new BsonDocument
                        {
                            {
                                "from",
                                context.DnsClientAddresses.CollectionNamespace.CollectionName
                            },
                            { "localField", "_id" },
                            { "foreignField", "ClientId" },
                            { "as", AddressesField },
                        }
                    )
                )
                .AppendStage<BsonDocument>(lastSeenStage)
                .AppendStage<BsonDocument>(
                    new BsonDocument(
                        "$addFields",
                        new BsonDocument(
                            HasSortValueField,
                            new BsonDocument(
                                "$ne",
                                new BsonArray
                                {
                                    new BsonDocument(
                                        "$ifNull",
                                        new BsonArray { "$" + LastSeenTicksField, BsonNull.Value }
                                    ),
                                    BsonNull.Value,
                                }
                            )
                        )
                    )
                );

            // Seen clients first (an explicit key rather than relying on where null sorts), newest
            // sighting first.
            sort = new BsonDocument
            {
                { HasSortValueField, -1 },
                { LastSeenTicksField, -1 },
                { "CreatedAtUtc", 1 },
                { "_id", 1 },
            };
        }
        else
        {
            sort = new BsonDocument
            {
                { HasSortValueField, -1 },
                { SortNameField, 1 },
                { "CreatedAtUtc", 1 },
                { "_id", 1 },
            };

            // A missing, null or empty display name counts as no name and sorts last. Names sort
            // lower-cased (case-insensitive) and coalesced, so unnamed clients tie and creation
            // order decides.
            pipeline = pipeline.AppendStage<BsonDocument>(
                new BsonDocument(
                    "$addFields",
                    new BsonDocument
                    {
                        {
                            SortNameField,
                            new BsonDocument(
                                "$toLower",
                                new BsonDocument("$ifNull", new BsonArray { "$DisplayName", "" })
                            )
                        },
                    }
                )
            );
            pipeline = pipeline.AppendStage<BsonDocument>(
                new BsonDocument(
                    "$addFields",
                    new BsonDocument(
                        HasSortValueField,
                        new BsonDocument("$ne", new BsonArray { "$" + SortNameField, "" })
                    )
                )
            );
        }

        return await pipeline
            .Sort(sort)
            .Skip(skip)
            .Limit(take)
            .AppendStage<BsonDocument>(
                new BsonDocument(
                    "$unset",
                    new BsonArray
                    {
                        AddressesField,
                        LastSeenTicksField,
                        HasSortValueField,
                        SortNameField,
                    }
                )
            )
            .As<DnsClientEntity>()
            .ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<int> CountAsync(
        DnsClientSearchCriteria criteria,
        CancellationToken stoppingToken = default
    ) =>
        (int)
            await Collection.CountDocumentsAsync(
                await BuildFilterAsync(criteria ?? DnsClientSearchCriteria.All, stoppingToken),
                cancellationToken: stoppingToken
            );

    /// <summary>
    ///     This method builds the filter shared by <see cref="SearchAsync" /> and
    ///     <see cref="CountAsync" />. A document can lack <see cref="DnsClientEntity.IsFavorite" />,
    ///     so "not a favorite" is matched as "not equal to true" rather than "equal to false", which
    ///     would skip such documents. A find cannot run a correlated subquery, so a presence filter
    ///     first collects the clients with an address seen since the cutoff (one distinct query on
    ///     the address collection) and then matches client ids in, or not in, that set.
    /// </summary>
    private async Task<FilterDefinition<DnsClientEntity>> BuildFilterAsync(
        DnsClientSearchCriteria criteria,
        CancellationToken stoppingToken
    )
    {
        FilterDefinitionBuilder<DnsClientEntity> builder = Builders<DnsClientEntity>.Filter;
        List<FilterDefinition<DnsClientEntity>> filters = [];

        if (criteria.Origin is { } origin)
        {
            FilterDefinition<DnsClientEntity> byOrigin = builder.Eq(
                client => client.Origin,
                origin
            );
            // A client document without Origin deserializes to Manual.
            filters.Add(
                origin == DnsClientOriginEnum.Manual
                    ? byOrigin | builder.Exists(client => client.Origin, false)
                    : byOrigin
            );
        }

        if (criteria.IsAcknowledged is { } acknowledged)
            filters.Add(builder.Eq(client => client.IsAcknowledged, acknowledged));

        switch (criteria.IsFavorite)
        {
            case true:
                filters.Add(builder.Eq(client => client.IsFavorite, true));
                break;
            case false:
                filters.Add(builder.Ne(client => client.IsFavorite, true));
                break;
        }

        if (criteria.SeenSinceUtc is { } seenSinceUtc)
            filters.Add(
                builder.In(client => client.Id, await SeenSinceAsync(seenSinceUtc, stoppingToken))
            );

        if (criteria.NotSeenSinceUtc is { } notSeenSinceUtc)
            filters.Add(
                builder.Nin(
                    client => client.Id,
                    await SeenSinceAsync(notSeenSinceUtc, stoppingToken)
                )
            );

        if (criteria.CreatedSinceUtc is { } createdSinceUtc)
            filters.Add(builder.Gte(client => client.CreatedAtUtc, createdSinceUtc));

        return filters.Count == 0 ? builder.Empty : builder.And(filters);
    }

    /// <summary>
    ///     This method lists the ids of every client with at least one address seen at or after
    ///     <paramref name="sinceUtc" />.
    /// </summary>
    private async Task<List<Guid>> SeenSinceAsync(
        DateTimeOffset sinceUtc,
        CancellationToken stoppingToken
    )
    {
        IAsyncCursor<Guid> cursor = await context.DnsClientAddresses.DistinctAsync(
            address => address.ClientId,
            address => address.LastSeenUtc != null && address.LastSeenUtc >= sinceUtc,
            cancellationToken: stoppingToken
        );
        return await cursor.ToListAsync(stoppingToken);
    }

    /// <summary>The temporary field holding a client's joined address rows during a last-seen sort.</summary>
    private const string AddressesField = "_ninlilAddresses";

    /// <summary>The temporary field holding a client's latest sighting, as UTC ticks, during a last-seen sort.</summary>
    private const string LastSeenTicksField = "_ninlilLastSeenTicks";

    /// <summary>The temporary field holding a client's lower-cased, coalesced display name during a display-name sort.</summary>
    private const string SortNameField = "_ninlilSortName";

    /// <summary>The temporary field saying whether a client has a value to sort by at all, so clients without one sort last.</summary>
    private const string HasSortValueField = "_ninlilHasSortValue";
}
