using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>
///     This class implements <see cref="INotificationDeliveryRepository" /> against MongoDB.
///     The due-for-retry lookup and the retention delete run as MongoDB filters and commands,
///     never in memory, because the collection can grow large. Its indexes are created at
///     startup by <see cref="Maintenance.MongoIndexCatalog" />.
/// </summary>
public class NotificationDeliveryMongoRepository
    : MongoRepositoryBase<NotificationDeliveryEntity>,
        INotificationDeliveryRepository
{
    /// <summary>
    ///     This constructor sets up the repository.
    /// </summary>
    /// <param name="context">The context to read collections from.</param>
    /// <param name="changeTracker">The change tracker to stage writes onto.</param>
    public NotificationDeliveryMongoRepository(
        NinlilDnsMongoContext context,
        MongoChangeTracker changeTracker
    )
        : base(context.NotificationDeliveries, changeTracker) { }

    /// <inheritdoc />
    /// <remarks>
    ///     The filter and the sort are served by the retry index for the requested channel kind, so
    ///     the server reads only the first <paramref name="maxCount" /> index entries. The sort
    ///     must stay on that one key: a second key (the id) is not in the index, and MongoDB would
    ///     then fetch and sort every due document for each batch of a sweep. Rows due at the same
    ///     moment come in no particular order.
    /// </remarks>
    public async Task<IReadOnlyList<NotificationDeliveryEntity>> ListDueForRetryAsync(
        DateTimeOffset asOfUtc,
        int maxCount,
        CancellationToken stoppingToken = default,
        NotificationChannelKindEnum? channelKind = null
    )
    {
        if (maxCount < 1)
            return [];

        FilterDefinition<NotificationDeliveryEntity> filter =
            Builders<NotificationDeliveryEntity>.Filter.Where(attempt =>
                attempt.Status == NotificationDeliveryStatusEnum.Pending
                && attempt.NextRetryDueUtc != null
                && attempt.NextRetryDueUtc <= asOfUtc
            );
        if (channelKind is { } kind)
            filter &= Builders<NotificationDeliveryEntity>.Filter.Eq(
                attempt => attempt.ChannelKind,
                kind
            );

        return await Collection
            .Find(filter)
            .SortBy(attempt => attempt.NextRetryDueUtc)
            .Limit(maxCount)
            .ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<int> DeleteCompletedOlderThanAsync(
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    )
    {
        DeleteResult result = await Collection.DeleteManyAsync(
            attempt =>
                attempt.Status != NotificationDeliveryStatusEnum.Pending
                && attempt.CompletedAtUtc != null
                && attempt.CompletedAtUtc < cutoffUtc,
            stoppingToken
        );
        return (int)result.DeletedCount;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<NotificationDeliveryEntity>> SearchByChannelIdAsync(
        Guid channelId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        await Collection
            .Find(attempt => attempt.ChannelId == channelId)
            .SortByDescending(attempt => attempt.CreatedAtUtc)
            .ThenByDescending(attempt => attempt.Id)
            .Skip(skip)
            .Limit(take)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<int> CountByChannelIdAsync(
        Guid channelId,
        CancellationToken stoppingToken = default
    ) =>
        (int)
            await Collection.CountDocumentsAsync(
                attempt => attempt.ChannelId == channelId,
                cancellationToken: stoppingToken
            );
}
