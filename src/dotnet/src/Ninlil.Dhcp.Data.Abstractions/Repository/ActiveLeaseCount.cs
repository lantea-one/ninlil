using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dhcp.Data.Abstractions.Repository;

/// <summary>Provides the active lease gauge for one DHCP scope and protocol.</summary>
/// <param name="ScopeId">The stable identifier recorded on the leases.</param>
/// <param name="ProtocolVersion">The protocol that issued the leases.</param>
/// <param name="Count">The number of active, unexpired leases.</param>
public sealed record ActiveLeaseCount(
    Guid ScopeId,
    InternetProtocolVersionEnum ProtocolVersion,
    long Count
);
