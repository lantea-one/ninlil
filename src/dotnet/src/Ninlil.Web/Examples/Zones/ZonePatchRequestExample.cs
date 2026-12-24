using System.Text.Json;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Zones;

/// <summary>
///     This class supplies the Swagger example for the RFC 7396 merge patch body of
///     <see cref="Controllers.ZonesController.Patch" />. The body is a <see cref="JsonElement" />
///     because a merge patch must tell an absent field, which is left as it is, from a present one;
///     no typed model can express that.
/// </summary>
public class ZonePatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <summary>
    ///     Returns a patch that changes the refresh interval without changing whether the zone
    ///     allows aging. It also clears the apex ANAME, inherits the CAA default and removes the
    ///     unsigned update allowance.
    /// </summary>
    public JsonElement GetExamples() =>
        JsonDocument
            .Parse(
                """{ "anameTarget": null, "autoManageCaaRecords": null, "unsignedUpdateNetworks": [], "agingRefreshInterval": "10.00:00:00" }"""
            )
            .RootElement.Clone();
}
