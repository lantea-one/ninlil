using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Net;

// Define our namespace.
namespace Ninlil.Dns.Server.QueryLog;

/// <summary>
///     Gives the query log and statistics the same address key at each privacy level.
/// </summary>
public static class QueryLogPrivacy
{
    /// <summary>
    ///     Returns the canonical host address for Full and DomainRedacted, the /24 or /64
    ///     subnet address for ClientAnonymized, and no address for FullyAnonymous.
    /// </summary>
    public static string ClientKey(IPAddress remoteAddress, QueryLogPrivacyLevelEnum privacyLevel)
    {
        if (remoteAddress == null || privacyLevel >= QueryLogPrivacyLevelEnum.FullyAnonymous)
            return null;

        IPAddress address = ClientAddress.Normalize(remoteAddress);
        if (privacyLevel < QueryLogPrivacyLevelEnum.ClientAnonymized)
            return address.ToString();

        Span<byte> bytes = stackalloc byte[16];
        address.TryWriteBytes(bytes, out int length);
        // Keep the first 24 IPv4 bits or the first 64 IPv6 bits. A mapped IPv4 address already
        // has its four-byte representation at this point.
        bytes[(length == 4 ? 3 : 8)..length].Clear();
        return new IPAddress(bytes[..length]).ToString();
    }
}
