using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Statistics;

/// <summary>Illustrates the statistics response returned to dashboard callers.</summary>
public sealed class StatisticsNodesExample : IExamplesProvider<IReadOnlyList<StatisticsNode>>
{
    /// <inheritdoc />
    public IReadOnlyList<StatisticsNode> GetExamples() =>
        [new(Guid.Parse("abbd037e-698b-4d18-964a-031654df9279"), "this node", true)];
}
