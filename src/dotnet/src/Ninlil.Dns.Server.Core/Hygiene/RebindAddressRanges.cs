using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Hygiene;

/// <summary>
///     Tests A and AAAA wire addresses against the local ranges selected from the IANA
///     special-purpose registries (RFC 6890). No IPAddress is allocated on a public answer.
/// </summary>
internal static class RebindAddressRanges
{
    /// <summary>IPv4-mapped IPv6 addresses follow the same policy as their IPv4 equivalents.</summary>
    public static bool IsPrivate(DnsResourceRecord record)
    {
        ReadOnlySpan<byte> bytes = record.Data;
        return record.Type switch
        {
            DnsResourceRecordTypeEnum.A when bytes.Length == 4 => IsLocalV4(bytes),
            DnsResourceRecordTypeEnum.Aaaa when bytes.Length == 16 => IsLocalV6(bytes),
            _ => false,
        };
    }

    private static bool IsLocalV4(ReadOnlySpan<byte> address) =>
        address[0] switch
        {
            0 or 10 or 127 => true,
            100 => address[1] is >= 64 and <= 127,
            169 => address[1] == 254,
            172 => address[1] is >= 16 and <= 31,
            192 => address[1] == 168,
            _ => false,
        };

    private static bool IsLocalV6(ReadOnlySpan<byte> address)
    {
        if (address[0] is 0xfc or 0xfd || (address[0] == 0xfe && (address[1] & 0xc0) == 0x80))
            return true;

        if (address[0] != 0 || address[..10].ContainsAnyExcept((byte)0))
            return false;

        if (address[10] == 0xff && address[11] == 0xff)
            return IsLocalV4(address[12..]);

        return address[15] == 1 && !address[10..15].ContainsAnyExcept((byte)0);
    }
}
