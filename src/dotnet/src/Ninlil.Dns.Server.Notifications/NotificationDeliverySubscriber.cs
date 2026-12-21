using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     This class is the <see cref="IDnsServerEventSubscriber{TEvent}" /> for notifications,
///     registered once for each of the seven notification event types (<c>DnsZoneChangedEvent</c>,
///     <c>DnsCacheEvictedEvent</c>, <c>DnssecZoneResigningCompletedEvent</c>,
///     <c>AcmeCertificateRenewalSucceededEvent</c>, <c>AcmeCertificateRenewalFailedEvent</c>,
///     <c>CloudDnsZoneSyncFailedEvent</c>, <c>TrustAnchorRolloverEvent</c>; see
///     <c>ServiceCollectionNotificationsExtension</c>); <see cref="NotificationEventCatalog" /> lists
///     them and is what a subscription's event type names are checked against. One generic class
///     is enough because
///     <see cref="Ninlil.Dns.Server.Core.Events.DnsServerEventDispatcher" /> resolves subscribers
///     for an event's exact runtime type.
///     <para>
///         <see cref="HandleAsync" /> starts delivery on a detached task and returns at once,
///         like <c>ZoneNotifyEventSubscriber</c> and <c>CaaRecordReconciliationEventSubscriber</c>:
///         the dispatcher handles one event at a time, and a slow or unreachable endpoint must
///         not hold up other subscribers and events. The task opens its own dependency injection
///         scope for the scoped <see cref="NotificationDeliveryService" />, because the dispatcher's
///         scope is disposed once every subscriber has returned, before delivery finishes.
///     </para>
/// </summary>
/// <typeparam name="TEvent">The notification event type this closed generic subscriber handles.</typeparam>
/// <param name="scopeFactory">The factory used to create a scope, and a <see cref="NotificationDeliveryService" />, per event.</param>
/// <param name="logger">The logger this subscriber records unhandled delivery-engine failures to.</param>
public sealed class NotificationDeliverySubscriber<TEvent>(
    IServiceScopeFactory scopeFactory,
    ILogger<NotificationDeliverySubscriber<TEvent>> logger
) : IDnsServerEventSubscriber<TEvent>
    where TEvent : IDnsServerEvent
{
    /// <inheritdoc />
    public ValueTask HandleAsync(TEvent domainEvent, CancellationToken stoppingToken)
    {
        // Fire and forget on purpose: DeliverAsync catches and logs its own failures, so the
        // discarded task cannot fault unobserved.
        _ = DeliverAsync(domainEvent, stoppingToken);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    ///     This method opens a scope and calls <see cref="NotificationDeliveryService.DeliverAsync" />.
    ///     Sender failures are recorded per delivery there, so this catch only logs other failures,
    ///     such as resolving services, reading channels or saving
    ///     the delivery.
    /// </summary>
    private async Task DeliverAsync(TEvent domainEvent, CancellationToken stoppingToken)
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            NotificationDeliveryService deliveryService =
                scope.ServiceProvider.GetRequiredService<NotificationDeliveryService>();

            await deliveryService.DeliverAsync(domainEvent, stoppingToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(
                exception,
                "Unhandled exception while delivering notifications for a {EventType} event.",
                typeof(TEvent).Name
            );
        }
    }
}
