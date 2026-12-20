// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports configured local DHCP modes and current pool utilization.</summary>
/// <param name="Dhcpv4Mode">The configured DHCPv4 mode.</param>
/// <param name="Dhcpv6Mode">The configured DHCPv6 mode.</param>
/// <param name="Scopes">The pools served by a local engine.</param>
public sealed record DhcpStatisticsSummary(
    DhcpStatisticsMode Dhcpv4Mode,
    DhcpStatisticsMode Dhcpv6Mode,
    IReadOnlyList<DhcpStatisticsScope> Scopes
);
