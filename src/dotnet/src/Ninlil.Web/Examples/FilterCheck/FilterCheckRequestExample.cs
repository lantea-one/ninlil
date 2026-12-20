using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.FilterCheck;

/// <summary>Shows how to check a domain for a client address in Swagger UI.</summary>
public sealed class FilterCheckRequestExample : IExamplesProvider<FilterCheckRequest>
{
    /// <inheritdoc />
    public FilterCheckRequest GetExamples() => new("ads.example.test", "192.0.2.17");
}
