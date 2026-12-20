using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Statistics;

/// <summary>Illustrates the statistics response returned to dashboard callers.</summary>
public sealed class DnsStatisticsUpstreamsExample
    : IExamplesProvider<IReadOnlyList<DnsUpstreamStatistics>>
{
    /// <inheritdoc />
    public IReadOnlyList<DnsUpstreamStatistics> GetExamples() =>
        [
            new(
                "upstream.example.test",
                842.5,
                80,
                [new(new DateTimeOffset(2026, 1, 1, 14, 0, 0, TimeSpan.Zero), 842.5, 80)]
            ),
        ];
}
