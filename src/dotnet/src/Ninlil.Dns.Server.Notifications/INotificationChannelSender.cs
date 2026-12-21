using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     Supplies the channel-specific part of notification delivery. The service renders once
///     and can send the saved payload concurrently with other deliveries of the same kind.
/// </summary>
public interface INotificationChannelSender
{
    /// <summary>The channel kind handled by this sender.</summary>
    NotificationChannelKindEnum Kind { get; }

    /// <summary>Builds the payload to retain in delivery history and reuse on every retry.</summary>
    string Render(
        NotificationChannelEntity channel,
        IDnsServerEvent domainEvent,
        string eventTypeName
    );

    /// <summary>Sends the rendered payload once using the channel's current destination and credentials.</summary>
    Task<DeliveryAttemptOutcome> SendAsync(
        NotificationChannelEntity channel,
        string payload,
        CancellationToken stoppingToken
    );
}
