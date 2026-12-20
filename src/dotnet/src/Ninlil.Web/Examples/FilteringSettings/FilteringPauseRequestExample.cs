using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.FilteringSettings;

/// <summary>Supplies the filtering settings Swagger example for a pause request.</summary>
public class FilteringPauseRequestExample : IExamplesProvider<FilteringPauseRequest>
{
    /// <summary>Returns a pause request.</summary>
    public FilteringPauseRequest GetExamples() => new(15);
}
