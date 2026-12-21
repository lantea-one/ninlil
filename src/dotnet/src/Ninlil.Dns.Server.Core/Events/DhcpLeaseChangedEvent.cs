using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Events;

/// <summary>
///     DHCP allocation, expiry and administration publish this lease transition for DNS registration,
///     client identity and notifications. Subscribers can identify the device even after the lease
///     has been released or quarantined.
/// </summary>
/// <param name="OccurredAtUtc">The UTC date and time the lease's state changed.</param>
/// <param name="LeaseId">The identifier of the lease that changed.</param>
/// <param name="ChangeKind">What happened to the lease.</param>
public record DhcpLeaseChangedEvent(
    DateTimeOffset OccurredAtUtc,
    Guid LeaseId,
    DhcpLeaseChangeKindEnum ChangeKind
) : IDnsServerEvent
{
    /// <summary>The address associated with the lease.</summary>
    public string IpAddress { get; init; }

    /// <summary>The device identity before any quarantine re-keying.</summary>
    public string ClientIdentifier { get; init; }

    /// <summary>The host name supplied by the device, when available.</summary>
    public string HostName { get; init; }

    /// <summary>The DHCP scope that owns the lease.</summary>
    public string ScopeName { get; init; }

    /// <summary>The IP address family of the lease.</summary>
    public InternetProtocolVersionEnum? ProtocolVersion { get; init; }
}
