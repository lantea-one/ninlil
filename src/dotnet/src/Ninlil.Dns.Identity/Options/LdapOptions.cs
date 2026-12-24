using System.Text.RegularExpressions;

// Define our namespace.
namespace Ninlil.Dns.Identity.Options;

/// <summary>
///     Connection and role settings for explicit directory sign-in. The settings API validates
///     edits, and the sign-in service checks the effective configuration again after overrides.
/// </summary>
public sealed partial class LdapOptions
{
    /// <summary>Configuration path shared by the options binder and settings API.</summary>
    public const string SectionName = "Identity:Ldap";

    /// <summary>Offers directory sign-in only when the other settings are complete.</summary>
    public bool Enable { get; set; }

    /// <summary>DNS name or IP address used to connect and verify the directory certificate.</summary>
    public string Host { get; set; } = "";

    /// <summary>TCP port for LDAP over implicit TLS.</summary>
    public int Port { get; set; } = 636;

    /// <summary>Bind and search DN with a single {username} as the first attribute value.</summary>
    public string UserDnTemplate { get; set; } = "";

    /// <summary>Each entry pairs a Ninlil role ID and a direct group DN separated by a vertical bar.</summary>
    public string[] GroupMappings { get; set; } = [];

    /// <summary>Reports whether a bind can be attempted with these settings.</summary>
    public bool IsReady() => Enable && ValidationError() is null;

    /// <summary>Checks a proposed configuration, allowing incomplete settings while sign-in is disabled.</summary>
    public string ValidationError()
    {
        if (Port is < 1 or > 65535)
            return "The LDAP port must be between 1 and 65535.";
        if (
            (Enable || !string.IsNullOrEmpty(Host))
            && (
                string.IsNullOrWhiteSpace(Host)
                || Host.Length > 253
                || Host.Contains('%')
                || Host.Contains('[')
                || Uri.CheckHostName(Host) == UriHostNameType.Unknown
            )
        )
            return "The LDAP host must be a DNS name or IP address without a scheme or port.";
        if (
            (Enable || !string.IsNullOrEmpty(UserDnTemplate))
            && (
                string.IsNullOrEmpty(UserDnTemplate)
                || UserDnTemplate.Length > 1024
                || !TemplatePattern().IsMatch(UserDnTemplate)
            )
        )
            return "Use a directory name such as uid={username},ou=people,dc=example,dc=test.";
        if (
            GroupMappings is null
            || GroupMappings.Length > 100
            || (Enable && GroupMappings.Length == 0)
        )
            return "Configure one to 100 group mappings before enabling LDAP.";
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string mapping in GroupMappings)
        {
            if (
                string.IsNullOrEmpty(mapping)
                || mapping.Length > 1061
                || mapping.IndexOf('|') != 36
                || !Guid.TryParseExact(mapping[..36], "D", out Guid roleId)
                || roleId == Guid.Empty
                || !GroupPattern().IsMatch(mapping[37..])
                || mapping != mapping.TrimEnd()
                || !seen.Add(mapping)
            )
                return "Each mapping must contain a role UUID, a vertical bar and a group DN. Remove duplicate mappings.";
        }
        return null;
    }

    /// <summary>Builds the exact bind DN without allowing an input name to change its structure.</summary>
    public bool TryGetUserDn(string userName, out string dn)
    {
        dn = null;
        // Restrict the substituted value to a simple login name with no RFC 4514 metacharacters.
        if (string.IsNullOrEmpty(userName) || !UserPattern().IsMatch(userName) || !IsReady())
            return false;
        dn = UserDnTemplate.Replace("{username}", userName, StringComparison.Ordinal);
        return true;
    }

    [GeneratedRegex(@"\A[a-zA-Z0-9@._-]{1,128}\z")]
    private static partial Regex UserPattern();

    [GeneratedRegex(
        @"\A[a-zA-Z][a-zA-Z0-9-]*=\{username\},[ ]*[a-zA-Z][a-zA-Z0-9-]*=[^{}\p{Cc}]+\z"
    )]
    private static partial Regex TemplatePattern();

    [GeneratedRegex(@"\A[a-zA-Z][a-zA-Z0-9-]*=[^\p{Cc}]+\z")]
    private static partial Regex GroupPattern();
}
