using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Events.Broker;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     This class is the catalog of the event types a notification channel can ask for: the
///     types <see cref="Extension.ServiceCollectionNotificationsExtension.AddNinlilDnsServerNotifications" />
///     registers a <see cref="NotificationDeliverySubscriber{TEvent}" /> for. Other registered events
///     (per-query events, user and role events) never reach a channel, so a
///     subscription naming one could never fire. <c>NotificationChannelsController</c> checks every
///     subscription's event type names with <see cref="IsDeliverable" />, and the admin
///     console's channel form receives the catalog from the controller. The registrations in the extension
///     must match <see cref="EventTypes" />; a test enforces it.
/// </summary>
public static class NotificationEventCatalog
{
    /// <summary>
    ///     This property lists the deliverable event types, in the order the extension registers
    ///     them.
    /// </summary>
    public static IReadOnlyList<Type> EventTypes { get; } =
    [
        typeof(DnsZoneChangedEvent),
        typeof(DnsCacheEvictedEvent),
        typeof(DnssecZoneResigningCompletedEvent),
        typeof(AcmeCertificateRenewalSucceededEvent),
        typeof(AcmeCertificateRenewalFailedEvent),
        typeof(CloudDnsZoneSyncFailedEvent),
        typeof(TrustAnchorRolloverEvent),
        typeof(ClientDiscoveredEvent),
        typeof(ClientWentOfflineEvent),
        typeof(ClientCameOnlineEvent),
        typeof(ClientAddressChangedEvent),
        typeof(DhcpLeaseChangedEvent),
    ];

    /// <summary>
    ///     This property lists the registry names (<c>DnsServerEventTypeRegistry</c>) of
    ///     <see cref="EventTypes" />, the names a subscription may use.
    /// </summary>
    public static IReadOnlyList<string> EventTypeNames { get; } =
    [
        .. EventTypes.Select(type =>
            DnsServerEventTypeRegistry.TryGetName(type, out string name)
                ? name
                : throw new InvalidOperationException(
                    $"{type.Name} is in the notification catalog but not in the event type registry."
                )
        ),
    ];

    /// <summary>
    ///     This method says whether a notification channel may name an event type.
    /// </summary>
    /// <param name="eventTypeName">The event type's registry name, for example <c>DnsZoneChanged</c>.</param>
    /// <returns>True when events of that type are delivered to channels; false for any other name, including registered ones.</returns>
    public static bool IsDeliverable(string eventTypeName) =>
        eventTypeName is not null && EventTypeNames.Contains(eventTypeName, StringComparer.Ordinal);
}
