using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.FilteringSettings;

/// <summary>Supplies the filtering settings Swagger example for a cleared pause.</summary>
public class FilteringResumeStatusExample : IExamplesProvider<FilteringPauseStatus>
{
    /// <summary>Returns a cleared pause.</summary>
    public FilteringPauseStatus GetExamples() => new(PausedUntilUtc: null);
}
