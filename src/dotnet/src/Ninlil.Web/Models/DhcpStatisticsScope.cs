using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports the current utilization of one scope.</summary>
/// <param name="ScopeId">The scope identifier.</param>
/// <param name="ScopeName">The scope name.</param>
/// <param name="ProtocolVersion">The address family.</param>
/// <param name="Kind">Whether the scope gives out addresses or prefixes.</param>
/// <param name="TotalSlots">The number of slots as a decimal string.</param>
/// <param name="LeasedCount">The number of active, unexpired leases.</param>
/// <param name="OfferedCount">The number of leases held by unexpired offers.</param>
/// <param name="ReservedCount">The number of enabled reservations.</param>
/// <param name="AvailableSlots">The unoccupied slots as a decimal string.</param>
/// <param name="UtilizationPercent">The fraction of distinct occupied slots as a percentage.</param>
public sealed record DhcpStatisticsScope(
    Guid ScopeId,
    string ScopeName,
    InternetProtocolVersionEnum ProtocolVersion,
    DhcpScopeKindEnum Kind,
    string TotalSlots,
    int LeasedCount,
    int OfferedCount,
    int ReservedCount,
    string AvailableSlots,
    double UtilizationPercent
)
{
    /// <summary>The percentage of pool slots occupied by an active lease.</summary>
    public double LeasedPercent { get; init; }

    /// <summary>The percentage occupied by offers, excluding slots with an active lease.</summary>
    public double OfferedPercent { get; init; }

    /// <summary>The percentage held by reservations without a lease or offer.</summary>
    public double ReservedPercent { get; init; }

    /// <summary>The percentage otherwise occupied, for example by quarantined addresses.</summary>
    public double OtherOccupiedPercent { get; init; }
}
