using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Statistics;

/// <summary>Illustrates the statistics response returned to dashboard callers.</summary>
public sealed class DnsStatisticsSeriesExample
    : IExamplesProvider<IReadOnlyList<DnsStatisticsPoint>>
{
    /// <inheritdoc />
    public IReadOnlyList<DnsStatisticsPoint> GetExamples() =>
        [new(new DateTimeOffset(2026, 1, 1, 14, 0, 0, TimeSpan.Zero), 250, 25, 110)];
}
