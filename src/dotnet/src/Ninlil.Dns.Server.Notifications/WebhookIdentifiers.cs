// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     External HTTP client configuration and stored webhook credentials depend on these
///     identifiers. They stay independent of the assembly and namespace names.
/// </summary>
internal static class WebhookIdentifiers
{
    private const string ServerPrefix = "Ninlil.Dns.Server.";

    /// <summary>The named client used by the webhook sender and its logging category.</summary>
    internal const string HttpClientName = ServerPrefix + "Webhooks";

    /// <summary>The Data Protection purpose for outbound credentials.</summary>
    internal const string AuthCredentials = ServerPrefix + "Webhooks.AuthCredentials";

    /// <summary>The separate Data Protection purpose for the signing secret.</summary>
    internal const string HmacSigningSecret = ServerPrefix + "Webhooks.HmacSigningSecret";
}
