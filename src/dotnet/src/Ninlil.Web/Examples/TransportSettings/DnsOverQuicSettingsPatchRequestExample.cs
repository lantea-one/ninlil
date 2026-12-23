using System.Text.Json;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.TransportSettings;

/// <summary>
///     This class supplies the Swagger example for the RFC 7396 merge patch body of
///     <see cref="Controllers.TransportSettingsController.PatchDnsOverQuic" />.
/// </summary>
public class DnsOverQuicSettingsPatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <summary>
    ///     Enable ClientID matching for new connections on a listener whose certificate
    ///     covers the client names under <c>dns.example</c>.
    /// </summary>
    public JsonElement GetExamples() =>
        JsonDocument
            .Parse(
                """
                {
                  "clientIdBaseName": "dns.example"
                }
                """
            )
            .RootElement.Clone();
}
