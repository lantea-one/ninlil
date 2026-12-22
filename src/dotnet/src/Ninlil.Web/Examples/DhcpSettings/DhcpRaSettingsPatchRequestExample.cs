using System.Text.Json;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.DhcpSettings;

/// <summary>
///     This class supplies the Swagger example for the RFC 7396 merge patch body of
///     <see cref="Controllers.DhcpSettingsController.PatchRa" />.
/// </summary>
public class DhcpRaSettingsPatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <summary>
    ///     This patch replaces the shared prefix and route lists and sets a different prefix
    ///     for eth1. The next advertisement uses these values.
    /// </summary>
    public JsonElement GetExamples() =>
        JsonDocument
            .Parse(
                """
                {
                  "recursiveDnsServers": ["2001:db8::1"],
                  "dnsSearchListDomains": ["homelab.internal"],
                  "prefixes": [
                    {
                      "prefix": "2001:db8:1::",
                      "prefixLength": 64,
                      "onLink": true,
                      "autonomous": true,
                      "validLifetime": "30.00:00:00",
                      "preferredLifetime": "7.00:00:00"
                    }
                  ],
                  "routes": [
                    {
                      "prefix": "2001:db8:5::",
                      "prefixLength": 64,
                      "preference": "High",
                      "routeLifetime": "00:30:00"
                    }
                  ],
                  "interfaceOverrides": [
                    {
                      "interfaceName": "eth1",
                      "exclude": false,
                      "prefixes": [{ "prefix": "2001:db8:2::", "prefixLength": 64 }],
                      "routerLifetime": "00:05:00"
                    }
                  ]
                }
                """
            )
            .RootElement.Clone();
}
