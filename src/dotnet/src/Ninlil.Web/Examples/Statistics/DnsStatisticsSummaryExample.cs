using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Statistics;

/// <summary>Illustrates the statistics response returned to dashboard callers.</summary>
public sealed class DnsStatisticsSummaryExample : IExamplesProvider<DnsStatisticsSummary>
{
    /// <inheritdoc />
    public DnsStatisticsSummary GetExamples() => new(250, 25, 110, 7, 1, 572.5);
}
