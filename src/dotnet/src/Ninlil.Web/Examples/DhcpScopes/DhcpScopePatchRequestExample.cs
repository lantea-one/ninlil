using System.Text.Json;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.DhcpScopes;

/// <summary>
///     This class supplies the Swagger example for the RFC 7396 merge patch body of
///     <see cref="Controllers.DhcpScopesController.Patch" />. The body is a
///     <see cref="JsonElement" /> because a merge patch must tell an absent field, which is left as
///     it is, from a present one; no typed model can express that.
/// </summary>
public class DhcpScopePatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <summary>
    ///     This patch changes how DNS registration handles a name conflict, narrows the pool and
    ///     excludes a block of addresses.
    /// </summary>
    public JsonElement GetExamples() =>
        JsonDocument
            .Parse(
                """
                { "hostNameConflictPolicy": "AppendSuffix", "rangeStartAddress": "192.168.1.150", "excludedRanges": ["192.168.1.155-192.168.1.159"] }
                """
            )
            .RootElement.Clone();
}
