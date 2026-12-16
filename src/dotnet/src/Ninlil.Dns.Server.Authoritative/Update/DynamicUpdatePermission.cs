using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Net;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Update;

/// <summary>
///     Determines who may submit an UPDATE and whose names they may change. A verified HMAC
///     key has zone-wide authority. Only a Kerberos identity can acquire a name.
/// </summary>
internal sealed record DynamicUpdatePermission(string Principal, bool CanOverrideOwner)
{
    private static readonly DnsName GssAlgorithm = DnsName.Parse("gss-tsig");

    /// <summary>Checks the zone's opt-in rules before any name or prerequisite lookup.</summary>
    public static DynamicUpdatePermission Authorize(ZoneEntity zone, DnsQueryContext context)
    {
        if (
            zone.Type is not (ZoneTypeEnum.Primary or ZoneTypeEnum.CloudPrimary)
            || !zone.DynamicUpdateEnabled
        )
            return null;

        if (context.Request.Tsig is null)
        {
            if (
                context.TransactionSignature is null
                && context.RemoteAddress is not null
                && zone.UnsignedUpdateNetworks?.Any(text =>
                    NetworkEntry.TryParse(text, out NetworkEntry network)
                    && network.Contains(context.RemoteAddress)
                ) == true
            )
                return new(null, false);
            return null;
        }

        if (context.TransactionSignature is not { IsVerified: true } signature)
            return null;
        if (context.Request.Tsig.AlgorithmName != GssAlgorithm)
            return
                signature.Principal is null
                && ZoneTsigKeyBinding.IsAllowed(zone.UpdateTsigKeyNames, signature.KeyName)
                ? new(null, true)
                : null;

        string principal = signature.Principal;
        if (
            !zone.GssUpdateEnabled
            || string.IsNullOrWhiteSpace(principal)
            || zone.GssUpdatePrincipals?.Any(pattern => Matches(pattern, principal)) != true
        )
            return null;
        return new(
            principal,
            zone.GssUpdateProxyPrincipals?.Any(pattern => Matches(pattern, principal)) == true
        );
    }

    /// <summary>Tests the entire case-sensitive Kerberos name. Only an asterisk is a wildcard.</summary>
    internal static bool Matches(string pattern, string principal)
    {
        if (string.IsNullOrEmpty(pattern))
            return false;

        string[] parts = pattern.Split('*');
        if (parts.Length == 1)
            return principal == pattern;

        // Reserve the literal prefix and suffix before matching the interior segments in order.
        if (
            parts[0].Length + parts[^1].Length > principal.Length
            || !principal.StartsWith(parts[0], StringComparison.Ordinal)
            || !principal.EndsWith(parts[^1], StringComparison.Ordinal)
        )
            return false;

        ReadOnlySpan<char> remaining = principal.AsSpan(
            parts[0].Length,
            principal.Length - parts[0].Length - parts[^1].Length
        );
        for (int i = 1; i < parts.Length - 1; i++)
        {
            int offset = remaining.IndexOf(parts[i].AsSpan(), StringComparison.Ordinal);
            if (offset < 0)
                return false;
            remaining = remaining[(offset + parts[i].Length)..];
        }
        return true;
    }
}
