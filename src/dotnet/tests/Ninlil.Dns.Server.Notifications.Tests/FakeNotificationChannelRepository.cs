using System.Linq.Expressions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests;

/// <summary>
///     This class is a read-only, in-memory <see cref="INotificationChannelRepository" /> for
///     <see cref="NotificationDeliveryServiceTests" /> and <see cref="NotificationDeliveryServiceHotReloadTests" />,
///     which test HTTP delivery and need no database. <see cref="ListEnabledAsync" /> filters
///     out disabled subscriptions like the real repositories, which
///     <c>DisabledSubscriptionIsNeverCalled</c> relies on. Write methods throw.
/// </summary>
/// <param name="subscriptions">The fixed set of subscriptions this fake repository serves.</param>
internal sealed class FakeNotificationChannelRepository(
    IReadOnlyList<NotificationChannelEntity> subscriptions
) : INotificationChannelRepository
{
    public Task<NotificationChannelEntity> FindByNameAsync(
        string name,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult(
            subscriptions.FirstOrDefault(subscription =>
                string.Equals(subscription.Name, name, StringComparison.Ordinal)
            )
        );

    public Task<IReadOnlyList<NotificationChannelEntity>> ListEnabledAsync(
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<NotificationChannelEntity>>([
            .. subscriptions.Where(subscription => !subscription.IsDisabled),
        ]);

    public Task<NotificationChannelEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(subscriptions.FirstOrDefault(subscription => subscription.Id == id));

    public Task<IReadOnlyList<NotificationChannelEntity>> ListAsync(
        Expression<Func<NotificationChannelEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<NotificationChannelEntity>>(
            predicate is null ? [.. subscriptions] : [.. subscriptions.Where(predicate.Compile())]
        );

    public Task<IReadOnlyList<NotificationChannelEntity>> SearchAsync(
        int skip,
        int take,
        NotificationChannelKindEnum? kind = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<NotificationChannelEntity>>([
            .. subscriptions
                .Where(subscription => kind is null || subscription.Kind == kind)
                .OrderBy(subscription => subscription.Name, StringComparer.Ordinal)
                .Skip(skip)
                .Take(take),
        ]);

    public Task<int> CountAsync(
        NotificationChannelKindEnum? kind = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult(
            subscriptions.Count(subscription => kind is null || subscription.Kind == kind)
        );

    public Task AddAsync(
        NotificationChannelEntity entity,
        CancellationToken stoppingToken = default
    ) => throw new NotSupportedException("This fake repository is read-only.");

    public void Update(NotificationChannelEntity entity) =>
        throw new NotSupportedException("This fake repository is read-only.");

    public void Remove(NotificationChannelEntity entity) =>
        throw new NotSupportedException("This fake repository is read-only.");
}
