using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core;

/// <summary>
///     Captures the lease details that DHCP publishers send to event subscribers.
/// </summary>
internal static class LeaseChangeEventFactory
{
    /// <summary>Captures a transition from the saved lease.</summary>
    internal static DhcpLeaseChangedEvent Create(
        DateTimeOffset now,
        LeaseEntity lease,
        DhcpLeaseChangeKindEnum kind
    ) => Create(now, lease, kind, lease.ClientIdentifier, lease.HostName);

    /// <summary>Uses the device identity captured before quarantine re-keys the saved row.</summary>
    internal static DhcpLeaseChangedEvent Create(
        DateTimeOffset now,
        LeaseEntity lease,
        DhcpLeaseChangeKindEnum kind,
        string clientIdentifier,
        string hostName
    ) =>
        new(now, lease.Id, kind)
        {
            IpAddress = lease.IpAddress,
            ClientIdentifier = clientIdentifier,
            HostName = hostName,
            ScopeName = lease.ScopeName,
            ProtocolVersion = lease.ProtocolVersion,
        };
}
