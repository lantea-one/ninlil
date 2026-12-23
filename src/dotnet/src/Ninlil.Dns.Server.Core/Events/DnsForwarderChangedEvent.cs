// Define our namespace.
namespace Ninlil.Dns.Server.Core.Events;

/// <summary>
///     This event reports forwarder changes to brokers and cluster sync. A global forwarder
///     that becomes node-local needs a deletion on peers while the local row still exists.
/// </summary>
/// <param name="OccurredAtUtc">The UTC date and time the forwarder changed.</param>
/// <param name="ForwarderId">The identifier of the forwarder that changed.</param>
/// <param name="IsDeleted">Whether the local row was removed.</param>
/// <param name="IsScoped">Whether this row belongs to a client or group.</param>
/// <param name="WasGlobal">Whether an edit replaces a global forwarder.</param>
public record DnsForwarderChangedEvent(
    DateTimeOffset OccurredAtUtc,
    Guid ForwarderId,
    bool IsDeleted = false,
    bool IsScoped = false,
    bool WasGlobal = false
) : IDnsServerEvent;
