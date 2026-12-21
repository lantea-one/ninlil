using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>
///     This interface extends <see cref="IRepository{TEntity}" /> with the lookups the notification
///     engine and the channel API need. Delivery attempts are listed
///     separately, through <see cref="INotificationDeliveryRepository" />.
/// </summary>
public interface INotificationChannelRepository : IRepository<NotificationChannelEntity>
{
    /// <summary>
    ///     This method looks up a notification channel by its exact name.
    /// </summary>
    /// <param name="name">The channel name to look up.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>The matching channel, or <see langword="null" /> if none exists.</returns>
    Task<NotificationChannelEntity> FindByNameAsync(
        string name,
        CancellationToken stoppingToken = default
    );

    /// <summary>
    ///     This method lists every enabled notification channel. For each event, the delivery engine
    ///     narrows this set by <see cref="NotificationChannelEntity.EventTypeNames" />.
    /// </summary>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    Task<IReadOnlyList<NotificationChannelEntity>> ListEnabledAsync(
        CancellationToken stoppingToken = default
    );

    /// <summary>
    ///     This method lists one page of notification channels, enabled and disabled, ordered by
    ///     name and paged in the database.
    /// </summary>
    /// <param name="skip">The number of matching channels to skip, for paging.</param>
    /// <param name="take">The maximum number of channels to return.</param>
    /// <param name="kind">The optional delivery mechanism to filter by.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>The matching page of channels, ordered by name.</returns>
    Task<IReadOnlyList<NotificationChannelEntity>> SearchAsync(
        int skip,
        int take,
        NotificationChannelKindEnum? kind = null,
        CancellationToken stoppingToken = default
    );

    /// <summary>
    ///     This method counts matching notification channels, for the total a paged response reports
    ///     next to <see cref="SearchAsync" />.
    /// </summary>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <param name="kind">The optional delivery mechanism to filter by.</param>
    /// <returns>The number of matching notification channels.</returns>
    Task<int> CountAsync(
        NotificationChannelKindEnum? kind = null,
        CancellationToken stoppingToken = default
    );
}
