// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Directory sign-in settings read by the console and accepted as individual merge patch fields.</summary>
/// <param name="Enable">Whether to offer explicit LDAP sign-in when fully configured.</param>
/// <param name="Host">Directory certificate name or IP address without a URL scheme.</param>
/// <param name="Port">Implicit TLS port, normally 636.</param>
/// <param name="UserDnTemplate">Entry DN with the first attribute value set to {username}.</param>
/// <param name="GroupMappings">Each item pairs a role UUID and a direct group DN separated by a vertical bar.</param>
public sealed record LdapSettingsDetail(
    bool Enable,
    string Host,
    int Port,
    string UserDnTemplate,
    string[] GroupMappings
);
