using System.Text.Json;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.FilteringSettings;

/// <summary>
///     This class supplies the Swagger example for the RFC 7396 merge patch body of
///     <see cref="Controllers.FilteringSettingsController.Patch" />. The body is a
///     <see cref="JsonElement" /> because a merge patch must tell an absent field from a present
///     one (see <see cref="Rewrites.DnsRewritePatchRequestExample" />).
/// </summary>
public class FilteringSettingsPatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <summary>
    ///     Enables filtering and selects AAAA queries for NODATA replies.
    /// </summary>
    public JsonElement GetExamples() =>
        JsonDocument
            .Parse(
                """
                {
                  "enable": true,
                  "blockedQueryTypes": ["AAAA"]
                }
                """
            )
            .RootElement.Clone();
}
