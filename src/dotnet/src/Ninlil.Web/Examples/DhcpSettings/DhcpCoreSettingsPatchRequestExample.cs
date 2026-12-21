using System.Text.Json;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.DhcpSettings;

/// <summary>
///     This class supplies the Swagger example for the RFC 7396 merge patch body of
///     <see cref="Controllers.DhcpSettingsController.PatchCore" />.
/// </summary>
public class DhcpCoreSettingsPatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <summary>
    ///     This method returns a patch that fixes the server identifier address and enables
    ///     conflict detection with a 250-millisecond timeout.
    /// </summary>
    public JsonElement GetExamples() =>
        JsonDocument
            .Parse(
                """
                {
                  "serverIdentifierAddress": "192.168.1.1",
                  "enableAddressConflictDetection": true,
                  "addressConflictProbeTimeout": "00:00:00.250"
                }
                """
            )
            .RootElement.Clone();
}
