using System.Net;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Transport;

/// <summary>
///     Maps a TLS server name to the untrusted client-group label carried by a DNS query.
///     DoT and DoQ both use exactly one label below the configured base, as covered by
///     a wildcard certificate. The connection's source address stays independent.
/// </summary>
public static class TlsClientId
{
    /// <summary>
    ///     Empty disables mapping. A base must leave space for a label and a separator
    ///     within the 253-character hostname limit. Accept a single terminal root dot.
    /// </summary>
    public static bool IsValidBaseName(string baseName)
    {
        if (string.IsNullOrEmpty(baseName))
            return true;
        ReadOnlySpan<char> name = WithoutRootDot(baseName);
        if (name.Length is 0 or > 251 || IPAddress.TryParse(name, out _))
            return false;
        foreach (Range label in name.Split('.'))
            if (!IsHostLabel(name[label]))
                return false;
        return true;
    }

    /// <summary>
    ///     Returns a lower-case ClientID for an exact child name. Missing SNI, invalid
    ///     configuration and unrelated names leave the connection unlabeled.
    /// </summary>
    public static string FromServerName(string serverName, string baseName)
    {
        baseName = baseName?.Trim();
        if (
            string.IsNullOrEmpty(baseName)
            || string.IsNullOrEmpty(serverName)
            || !IsValidBaseName(baseName)
        )
            return null;

        ReadOnlySpan<char> host = WithoutRootDot(serverName);
        ReadOnlySpan<char> suffix = WithoutRootDot(baseName);
        int dot = host.IndexOf('.');
        if (
            host.Length > 253
            || !System.Text.Ascii.IsValid(host)
            || dot <= 0
            || !IsHostLabel(host[..dot])
            || !host[(dot + 1)..].Equals(suffix, StringComparison.OrdinalIgnoreCase)
            || IPAddress.TryParse(host, out _)
        )
            return null;

        return host[..dot].ToString().ToLowerInvariant();
    }

    private static ReadOnlySpan<char> WithoutRootDot(string value) =>
        value.EndsWith('.') ? value.AsSpan(0, value.Length - 1) : value.AsSpan();

    private static bool IsHostLabel(ReadOnlySpan<char> label)
    {
        if (label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-')
            return false;
        foreach (char character in label)
            if (!char.IsAsciiLetterOrDigit(character) && character != '-')
                return false;
        return true;
    }
}
