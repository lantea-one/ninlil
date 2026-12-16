using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Zones;

/// <summary>
///     Supplies the Swagger examples for creating an Active Directory zone pair with or
///     without the optional service locator records.
/// </summary>
public class ActiveDirectoryZoneTemplateRequestExample
    : IMultipleExamplesProvider<ActiveDirectoryZoneTemplateRequest>
{
    /// <inheritdoc />
    public IEnumerable<SwaggerExample<ActiveDirectoryZoneTemplateRequest>> GetExamples() =>
        [
            new()
            {
                Name = "Zones for dynamic registration",
                Summary = "Creates the primary zones so clients can register their records.",
                Value = new ActiveDirectoryZoneTemplateRequest("corp.example", "CORP.EXAMPLE"),
            },
            new()
            {
                Name = "Zones with static locator records",
                Summary =
                    "Creates both zones and adds service locator records for the supplied controller.",
                Value = new ActiveDirectoryZoneTemplateRequest(
                    "corp.example",
                    "CORP.EXAMPLE",
                    [new ActiveDirectoryControllerRequest("dc1.corp.example", ["192.0.2.10"])],
                    AddLocatorRecords: true
                ),
            },
        ];
}
