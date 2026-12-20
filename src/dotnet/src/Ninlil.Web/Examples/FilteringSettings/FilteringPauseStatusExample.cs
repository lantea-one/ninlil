using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.FilteringSettings;

/// <summary>Supplies the filtering settings Swagger example for the saved deadline.</summary>
public class FilteringPauseStatusExample : IExamplesProvider<FilteringPauseStatus>
{
    internal static readonly DateTimeOffset Deadline = new(2030, 1, 1, 12, 15, 0, TimeSpan.Zero);

    /// <summary>Returns the saved deadline.</summary>
    public FilteringPauseStatus GetExamples() => new(Deadline);
}
