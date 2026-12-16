using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Zones;

/// <summary>
///     Supplies the Swagger example for the identifiers the template API returns after both
///     Active Directory zones have been created.
/// </summary>
public class ActiveDirectoryZoneTemplateResponseExample
    : IExamplesProvider<ActiveDirectoryZoneTemplateResponse>
{
    /// <inheritdoc />
    public ActiveDirectoryZoneTemplateResponse GetExamples() =>
        new(
            Guid.Parse("04d5d7be-e8e4-4f8a-873a-18b20f53175a"),
            Guid.Parse("1bb79c52-eb15-4db6-9dc9-131c60e3bfb5")
        );
}
