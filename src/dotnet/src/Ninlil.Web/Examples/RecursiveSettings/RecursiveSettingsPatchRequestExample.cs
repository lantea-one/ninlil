using System.Text.Json;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.RecursiveSettings;

/// <summary>
///     This class supplies the Swagger example for the RFC 7396 merge patch body of
///     <see cref="Controllers.RecursiveSettingsController.Patch" />. The body is a
///     <see cref="JsonElement" /> because a merge patch must tell an absent field from a present
///     one (see <see cref="Rewrites.DnsRewritePatchRequestExample" />).
/// </summary>
public class RecursiveSettingsPatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <summary>
    ///     This example enables recursion and caps cache lifetimes at an hour.
    /// </summary>
    public JsonElement GetExamples() =>
        JsonDocument
            .Parse(
                """
                {
                  "enableRecursion": true,
                  "minimumCacheTimeToLive": "00:00:00",
                  "maximumCacheTimeToLive": "01:00:00"
                }
                """
            )
            .RootElement.Clone();
}
