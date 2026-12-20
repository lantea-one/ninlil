using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dns.Common.Enum;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Statistics;

/// <summary>Illustrates a DHCP dashboard statistics response.</summary>
public sealed class DhcpStatisticsSummaryExample : IExamplesProvider<DhcpStatisticsSummary>
{
    /// <inheritdoc />
    public DhcpStatisticsSummary GetExamples() =>
        new(
            DhcpStatisticsMode.Local,
            DhcpStatisticsMode.Relay,
            [
                new(
                    Guid.Parse("a1b2c3d4-5e6f-4708-9192-a3b4c5d6e7f1"),
                    "Home LAN",
                    InternetProtocolVersionEnum.IPv4,
                    DhcpScopeKindEnum.AddressAssignment,
                    "101",
                    12,
                    1,
                    3,
                    "85",
                    1600d / 101
                )
                {
                    LeasedPercent = 1200d / 101,
                    OfferedPercent = 100d / 101,
                    ReservedPercent = 200d / 101,
                    OtherOccupiedPercent = 100d / 101,
                },
            ]
        );
}
