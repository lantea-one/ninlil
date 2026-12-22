using System.Linq.Expressions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests.Fakes;

/// <summary>
///     This class is a list-backed <see cref="INotificationDeliveryRepository" /> for the
///     delivery tests, which test the retry state machine and need no database. Its queries
///     match the EF Core repository's filters. <see cref="Items" /> is public so a test can
///     check what <see cref="NotificationDeliveryService" /> saved (its
///     <see cref="NotificationDeliveryEntity.Status" />,
///     <see cref="NotificationDeliveryEntity.NextRetryDueUtc" /> and so on).
/// </summary>
public sealed class FakeNotificationDeliveryRepository : INotificationDeliveryRepository
{
    /// <summary>
    ///     Exposes mutable fixture rows so tests can seed retries and inspect saved outcomes.
    /// </summary>
    public readonly List<NotificationDeliveryEntity> Items = [];

    /// <summary>Returns the tracked delivery with the given identifier, if present.</summary>
    public Task<NotificationDeliveryEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>Copies rows matching the optional predicate into a snapshot list.</summary>
    public Task<IReadOnlyList<NotificationDeliveryEntity>> ListAsync(
        Expression<Func<NotificationDeliveryEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<NotificationDeliveryEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>Tracks the supplied row so tests can inspect delivery outcomes.</summary>
    public Task AddAsync(
        NotificationDeliveryEntity entity,
        CancellationToken stoppingToken = default
    )
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>Leaves the tracked object in place because callers mutate it directly.</summary>
    public void Update(NotificationDeliveryEntity entity) { }

    /// <summary>Removes a tracked row from the in-memory store.</summary>
    public void Remove(NotificationDeliveryEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Gets the number of <see cref="ListDueForRetryAsync" /> calls, so a test can check how
    ///     many reads a sweep made.
    /// </summary>
    public int DueReadCount { get; private set; }

    /// <summary>
    ///     Gets the size limit passed to each <see cref="ListDueForRetryAsync" /> call, in order.
    /// </summary>
    public List<int> DueReadLimits { get; } = [];

    /// <summary>
    ///     Returns a limited batch of pending, due rows in due-time and identifier order and records
    ///     the read.
    /// </summary>
    public Task<IReadOnlyList<NotificationDeliveryEntity>> ListDueForRetryAsync(
        DateTimeOffset asOfUtc,
        int maxCount,
        CancellationToken stoppingToken = default,
        NotificationChannelKindEnum? channelKind = null
    )
    {
        DueReadCount++;
        DueReadLimits.Add(maxCount);
        return Task.FromResult<IReadOnlyList<NotificationDeliveryEntity>>([
            .. Items
                .Where(item =>
                    item.Status == NotificationDeliveryStatusEnum.Pending
                    && (channelKind is null || item.ChannelKind == channelKind)
                    && item.NextRetryDueUtc is not null
                    && item.NextRetryDueUtc <= asOfUtc
                )
                .OrderBy(item => item.NextRetryDueUtc)
                .ThenBy(item => item.Id)
                .Take(maxCount),
        ]);
    }

    /// <summary>
    ///     Removes only terminal rows completed before the cutoff and reports the deletion count.
    /// </summary>
    public Task<int> DeleteCompletedOlderThanAsync(
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    )
    {
        int removed = Items.RemoveAll(item =>
            item.Status != NotificationDeliveryStatusEnum.Pending
            && item.CompletedAtUtc is not null
            && item.CompletedAtUtc < cutoffUtc
        );
        return Task.FromResult(removed);
    }

    /// <summary>
    ///     Pages the channel's deliveries newest first, breaking timestamp ties by identifier.
    /// </summary>
    public Task<IReadOnlyList<NotificationDeliveryEntity>> SearchByChannelIdAsync(
        Guid channelId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<NotificationDeliveryEntity>>([
            .. Items
                .Where(item => item.ChannelId == channelId)
                .OrderByDescending(item => item.CreatedAtUtc)
                .ThenByDescending(item => item.Id)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>Counts the in-memory deliveries belonging to the requested channel.</summary>
    public Task<int> CountByChannelIdAsync(
        Guid channelId,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => item.ChannelId == channelId));
}
