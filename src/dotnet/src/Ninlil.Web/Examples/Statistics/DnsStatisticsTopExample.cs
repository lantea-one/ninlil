using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Statistics;

/// <summary>Illustrates the statistics response returned to dashboard callers.</summary>
public sealed class DnsStatisticsTopExample : IExamplesProvider<IReadOnlyList<StatisticsCount>>
{
    /// <inheritdoc />
    public IReadOnlyList<StatisticsCount> GetExamples() =>
        [new("www.example.test.", 74), new("mx.example.test.", 12)];
}
