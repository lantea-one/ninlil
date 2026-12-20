using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Statistics;

/// <summary>Illustrates a DHCP dashboard statistics response.</summary>
public sealed class DhcpStatisticsSeriesExample
    : IExamplesProvider<IReadOnlyList<DhcpStatisticsPoint>>
{
    /// <inheritdoc />
    public IReadOnlyList<DhcpStatisticsPoint> GetExamples() =>
        [
            new(
                new DateTimeOffset(2026, 1, 1, 14, 0, 0, TimeSpan.Zero),
                [new("DISCOVER", 2)],
                [new("OFFER", 2)],
                0,
                0,
                0,
                12,
                [new(Guid.Parse("a1b2c3d4-5e6f-4708-9192-a3b4c5d6e7f1"), 12)]
            ),
        ];
}
