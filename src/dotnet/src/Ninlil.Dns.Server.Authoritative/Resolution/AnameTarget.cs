using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Resolution;

/// <summary>Validates the operator-supplied target shared by zone writes and cache loads.</summary>
public static class AnameTarget
{
    /// <summary>Returns the absolute lower-case DNS name, excluding the root and the alias itself.</summary>
    public static bool TryNormalize(string value, string zoneName, out string normalized)
    {
        normalized = null;
        if (
            value is not { Length: > 0 and <= 255 }
            || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            || !DnsName.TryParse(value, out DnsName target)
            || target.IsRoot
            || !DnsName.TryParse(zoneName, out DnsName apex)
            || target == apex
        )
            return false;
        normalized = target.ToCanonicalLower().ToString();
        return true;
    }
}
