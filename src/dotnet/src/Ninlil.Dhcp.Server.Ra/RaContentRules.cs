using System.Net;
using System.Net.Sockets;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Ra;

/// <summary>
///     This class is the one source of the limits a Router Advertisement's content must respect.
///     The settings controller uses it to reject a bad value with a message that names the field;
///     <see cref="RaAdvertisementProvider" /> uses it to skip or clamp a bad value that reached
///     the configuration file by hand, so building an advertisement never throws. It also holds
///     the size limits that keep each option within one advertisement datagram of 1240 octets,
///     the IPv6 minimum link MTU of 1280 (RFC 8200 Section 5) minus the 40-octet IPv6 header. A
///     larger datagram may be fragmented, and hosts drop fragmented Neighbor Discovery messages
///     (RFC 6980 Section 5). The listener (<c>Ninlil.Dhcp.Protocol.Ra.Icmpv6RaListener</c>)
///     splits a larger message, but cannot split one option. Every
///     <c>Check*</c> method returns <see langword="null" /> when the value is acceptable and an
///     error message otherwise.
/// </summary>
public static class RaContentRules
{
    /// <summary>
    ///     This field holds the largest Router Lifetime in seconds: the field is 16 bits wide
    ///     (RFC 4861 Section 4.2; RFC 8319 Section 4 raises the old 9000 s cap to the field width).
    /// </summary>
    public const int MaxRouterLifetimeSeconds = ushort.MaxValue;

    /// <summary>
    ///     This field holds the largest Reachable Time in milliseconds (RFC 4861 Section 6.2.1,
    ///     MAX_REACHABLE_TIME: one hour).
    /// </summary>
    public const uint MaxReachableTimeMilliseconds = 3_600_000;

    /// <summary>
    ///     This field holds the smallest link MTU an MTU option may carry (RFC 8200 Section 5).
    /// </summary>
    public const uint MinLinkMtu = 1280;

    /// <summary>
    ///     This field holds the most addresses one RDNSS option may carry. The option must fit
    ///     one datagram next to the 16-octet ICMPv6 and Router Advertisement header and the 8-octet
    ///     Source Link-Layer Address and MTU options the listener repeats in every part:
    ///     (1240 - 16 - 8 - 8 - 8 option header) / 16 = 75 (RFC 8106 Section 5.1 allows 127 on
    ///     the wire).
    /// </summary>
    public const int MaxRecursiveDnsServers = 75;

    /// <summary>
    ///     This field holds the largest size in octets of the DNS Search List option, including its
    ///     8-octet header and fixed fields and the padding: 1240 - 16 - 8 - 8 = 1208, for the same
    ///     reason as <see cref="MaxRecursiveDnsServers" /> (RFC 8106 Section 5.2).
    /// </summary>
    public const int MaxDnsSearchListOctets = 1208;

    /// <summary>
    ///     This field holds the smallest allowed unsolicited advertisement interval in seconds
    ///     (RFC 4861 Section 6.2.1, MinRtrAdvInterval lower bound).
    /// </summary>
    public const int MinIntervalSeconds = 3;

    /// <summary>
    ///     This field holds the smallest allowed maximum advertisement interval in seconds (RFC
    ///     4861 Section 6.2.1, MaxRtrAdvInterval lower bound).
    /// </summary>
    public const int MinMaxIntervalSeconds = 4;

    /// <summary>
    ///     This field holds the largest allowed maximum advertisement interval in seconds. RFC
    ///     4861 Section 6.2.1 caps MaxRtrAdvInterval at 1800 s; RFC 8319 Section 4 changes that cap
    ///     to 65535 s, the limit here.
    /// </summary>
    public const int MaxMaxIntervalSeconds = ushort.MaxValue;

    /// <summary>
    ///     This field holds the largest ratio of the minimum to the maximum interval (RFC 4861
    ///     Section 6.2.1: MinRtrAdvInterval must be at most 0.75 times MaxRtrAdvInterval).
    /// </summary>
    public const double MaxMinToMaxRatio = 0.75;

    /// <summary>
    ///     This method checks a Router Lifetime: 0 to 65 535 seconds.
    /// </summary>
    public static string CheckRouterLifetime(TimeSpan value, string field = "routerLifetime")
    {
        if (value < TimeSpan.Zero)
            return $"'{field}' must not be negative.";

        return value.TotalSeconds > MaxRouterLifetimeSeconds
            ? $"'{field}' must be at most {TimeSpan.FromSeconds(MaxRouterLifetimeSeconds)} "
                + $"({MaxRouterLifetimeSeconds} seconds)."
            : null;
    }

    /// <summary>
    ///     This method checks a Reachable Time: 0 to one hour.
    /// </summary>
    public static string CheckReachableTime(TimeSpan value, string field = "reachableTime")
    {
        if (value < TimeSpan.Zero)
            return $"'{field}' must not be negative.";

        return value.TotalMilliseconds > MaxReachableTimeMilliseconds
            ? $"'{field}' must be at most "
                + $"{TimeSpan.FromMilliseconds(MaxReachableTimeMilliseconds)} "
                + $"({MaxReachableTimeMilliseconds} milliseconds)."
            : null;
    }

    /// <summary>
    ///     This method checks a Retrans Timer: 0 to <see cref="uint.MaxValue" /> milliseconds.
    /// </summary>
    public static string CheckRetransTimer(TimeSpan value, string field = "retransTimer")
    {
        if (value < TimeSpan.Zero)
            return $"'{field}' must not be negative.";

        return value.TotalMilliseconds > uint.MaxValue
            ? $"'{field}' must be at most {uint.MaxValue} milliseconds."
            : null;
    }

    /// <summary>
    ///     This method checks a lifetime that only has to be non-negative (RDNSS, DNSSL, route
    ///     and prefix lifetimes; values above 32 bits mean infinity on the wire).
    /// </summary>
    public static string CheckLifetime(TimeSpan value, string field) =>
        value < TimeSpan.Zero ? $"'{field}' must not be negative." : null;

    /// <summary>
    ///     This method checks a link MTU: absent, or at least <see cref="MinLinkMtu" />.
    /// </summary>
    public static string CheckLinkMtu(uint? value, string field = "linkMtu") =>
        value is < MinLinkMtu
            ? $"'{field}' must be at least {MinLinkMtu} (the IPv6 minimum link MTU)."
            : null;

    /// <summary>
    ///     This method checks one RDNSS address: IPv6, and neither unspecified, multicast nor an
    ///     IPv4-mapped address.
    /// </summary>
    public static string CheckRecursiveDnsServer(string text)
    {
        if (!IPAddress.TryParse(text, out IPAddress address))
            return $"'{text}' is not a valid IP address.";

        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.IsIPv4MappedToIPv6)
            return $"'{text}' is not an IPv6 address; a Router Advertisement carries IPv6 DNS "
                + "servers only.";

        if (address.Equals(IPAddress.IPv6Any) || address.IsIPv6Multicast)
            return $"'{text}' is not a usable DNS server address.";

        return null;
    }

    /// <summary>
    ///     This method checks the number of RDNSS addresses: at most
    ///     <see cref="MaxRecursiveDnsServers" />.
    /// </summary>
    public static string CheckRecursiveDnsServerCount(int count) =>
        count > MaxRecursiveDnsServers
            ? $"'recursiveDnsServers' must hold at most {MaxRecursiveDnsServers} addresses."
            : null;

    /// <summary>
    ///     This method returns the size in octets the DNS Search List option has on the wire for
    ///     the given names: the 8-octet header and fixed fields, then each name as its labels with
    ///     one length octet each and a root label, padded to a multiple of 8 (RFC 8106 Section
    ///     5.2). The names must be valid (see <c>RaDnsSearchListOption.IsValidDomainName</c>).
    /// </summary>
    public static int EncodedDnsSearchListOctets(IEnumerable<string> domainNames)
    {
        int nameOctets = 0;

        foreach (string domainName in domainNames)
        {
            // "a.b" encodes as 1 a 1 b 0: the text plus a length octet and the root label. A
            // name of dots only is the root label alone.
            string trimmed = domainName.Trim('.');
            nameOctets += trimmed.Length == 0 ? 1 : trimmed.Length + 2;
        }

        return 8 + (nameOctets + 7) / 8 * 8;
    }

    /// <summary>
    ///     This method checks that the DNS Search List option for the given valid names fits
    ///     <see cref="MaxDnsSearchListOctets" /> (see <see cref="EncodedDnsSearchListOctets" />).
    /// </summary>
    public static string CheckDnsSearchListSize(
        IReadOnlyList<string> domainNames,
        string field = "dnsSearchListDomains"
    ) =>
        domainNames.Count > 0 && EncodedDnsSearchListOctets(domainNames) > MaxDnsSearchListOctets
            ? $"'{field}' must encode to at most {MaxDnsSearchListOctets} octets; the names "
                + "are too long to advertise in one Router Advertisement."
            : null;

    /// <summary>Checks a shared or per-interface prefix list for the settings API and identifies the first invalid field.</summary>
    public static string CheckPrefixes(
        IReadOnlyList<RaAdvertisedPrefixOptions> prefixes,
        string field
    )
    {
        if (prefixes is null)
            return $"'{field}' must be a list.";
        HashSet<(IPAddress, int)> seen = [];
        for (int i = 0; i < prefixes.Count; i++)
        {
            string error = CheckAdvertisedPrefix(prefixes[i], $"{field}[{i}]", seen, out _);
            if (error is not null)
                return error;
        }
        return null;
    }

    // Returning the parsed address lets the provider send the same network that passed validation.
    internal static string CheckAdvertisedPrefix(
        RaAdvertisedPrefixOptions entry,
        string field,
        HashSet<(IPAddress, int)> seen,
        out IPAddress address
    )
    {
        address = null;
        if (entry is null)
            return $"'{field}' must be a prefix object.";
        if (CheckPrefixLength(entry.PrefixLength) is string lengthError)
            return $"'{field}.prefixLength': {lengthError}";
        if (CheckPrefixAddress(entry.Prefix, false, out address) is string addressError)
            return $"'{field}.prefix': {addressError}";
        // IPAddress.TryParse also accepts bracketed endpoints, which are not network addresses.
        if (entry.Prefix.Contains('['))
            return $"'{field}.prefix' must be an IPv6 address without brackets or a port.";
        if (entry.Prefix.Contains('%') || !address.Equals(Mask(address, entry.PrefixLength)))
            return $"'{field}.prefix' must be a network address with zero host bits and no scope identifier.";
        // RFC 4862 §5.5.3(d) requires the prefix and interface identifier to fill 128 bits.
        // Ninlil supports SLAAC on links with a 64-bit interface identifier.
        if (entry.Autonomous && entry.PrefixLength != 64)
            return $"'{field}.prefixLength' must be 64 when autonomous is enabled.";
        if (
            CheckPrefixLifetimes(
                entry.ValidLifetime,
                entry.PreferredLifetime,
                field + ".validLifetime",
                field + ".preferredLifetime"
            )
            is string lifetimeError
        )
            return lifetimeError;
        if (!seen.Add((address, entry.PrefixLength)))
            return $"'{field}.prefix' duplicates an earlier prefix with the same length.";
        return null;
    }

    /// <summary>
    ///     This method checks a prefix length: 0 to 128.
    /// </summary>
    public static string CheckPrefixLength(int length) =>
        length is < 0 or > 128
            ? $"'{length}' is not a valid prefix length -- it must be between 0 and 128."
            : null;

    /// <summary>
    ///     This method checks a prefix to advertise for SLAAC: an IPv6 address that is neither
    ///     multicast nor link-local (RFC 4861 Section 6.2.1: the link-local prefix SHOULD NOT be
    ///     advertised), with a length of 0 to 128.
    /// </summary>
    public static string CheckPrefix(string text, int length) =>
        CheckPrefixLength(length) ?? CheckPrefixAddress(text, allowLinkLocal: false, out _);

    /// <summary>
    ///     This method checks a route prefix: as <see cref="CheckPrefix" />, but link-local is
    ///     allowed and a length of 0 needs no address.
    /// </summary>
    public static string CheckRoutePrefix(string text, int length)
    {
        string lengthError = CheckPrefixLength(length);
        if (lengthError is not null)
            return lengthError;

        return length == 0 ? null : CheckPrefixAddress(text, allowLinkLocal: true, out _);
    }

    /// <summary>
    ///     This method checks that a prefix's preferred lifetime does not exceed its valid
    ///     lifetime; hosts ignore the option otherwise (RFC 4862 Section 5.5.3 (c)).
    /// </summary>
    public static string CheckPrefixLifetimes(TimeSpan validLifetime, TimeSpan preferredLifetime) =>
        CheckPrefixLifetimes(
            validLifetime,
            preferredLifetime,
            "validLifetime",
            "preferredLifetime"
        );

    private static string CheckPrefixLifetimes(
        TimeSpan validLifetime,
        TimeSpan preferredLifetime,
        string validField,
        string preferredField
    )
    {
        string error =
            CheckLifetime(validLifetime, validField)
            ?? CheckLifetime(preferredLifetime, preferredField);

        if (error is not null)
            return error;

        return preferredLifetime > validLifetime
            ? $"'{preferredField}' must not exceed '{validField}'."
            : null;
    }

    /// <summary>
    ///     This method validates a prefix to advertise and clears its host bits, so
    ///     <c>2001:db8::1/64</c> becomes <c>2001:db8::</c>. It returns <see langword="false" />
    ///     when <see cref="CheckPrefix" /> would reject the pair.
    /// </summary>
    public static bool TryNormalizePrefix(string text, int length, out IPAddress masked)
    {
        masked = null;

        if (
            CheckPrefixLength(length) is not null
            || CheckPrefixAddress(text, allowLinkLocal: false, out IPAddress address) is not null
        )
            return false;

        masked = Mask(address, length);
        return true;
    }

    /// <summary>
    ///     This method validates a route prefix and clears its host bits. A length of 0 yields
    ///     <see cref="IPAddress.IPv6Any" /> whatever the text says.
    /// </summary>
    public static bool TryNormalizeRoutePrefix(string text, int length, out IPAddress masked)
    {
        masked = null;

        if (CheckPrefixLength(length) is not null)
            return false;

        if (length == 0)
        {
            masked = IPAddress.IPv6Any;
            return true;
        }

        if (CheckPrefixAddress(text, allowLinkLocal: true, out masked) is not null)
            return false;

        masked = Mask(masked, length);
        return true;
    }

    /// <summary>
    ///     This method checks the advertisement interval pair: the minimum at least
    ///     <see cref="MinIntervalSeconds" /> seconds, the maximum between
    ///     <see cref="MinMaxIntervalSeconds" /> and <see cref="MaxMaxIntervalSeconds" /> seconds,
    ///     and the minimum at most <see cref="MaxMinToMaxRatio" /> times the maximum.
    /// </summary>
    public static string CheckIntervals(TimeSpan minimum, TimeSpan maximum)
    {
        if (minimum.TotalSeconds < MinIntervalSeconds)
            return $"'minRouterAdvertisementInterval' must be at least {MinIntervalSeconds} "
                + "seconds.";

        if (maximum.TotalSeconds < MinMaxIntervalSeconds)
            return $"'maxRouterAdvertisementInterval' must be at least {MinMaxIntervalSeconds} "
                + "seconds.";

        if (maximum.TotalSeconds > MaxMaxIntervalSeconds)
            return $"'maxRouterAdvertisementInterval' must be at most "
                + $"{TimeSpan.FromSeconds(MaxMaxIntervalSeconds)} ({MaxMaxIntervalSeconds} "
                + "seconds).";

        return minimum.TotalSeconds > MaxMinToMaxRatio * maximum.TotalSeconds
            ? $"'minRouterAdvertisementInterval' ({minimum}) must be at most "
                + $"{MaxMinToMaxRatio} times 'maxRouterAdvertisementInterval' ({maximum})."
            : null;
    }

    /// <summary>
    ///     This method parses a prefix address and applies the family and range rules shared by
    ///     prefixes and routes.
    /// </summary>
    private static string CheckPrefixAddress(
        string text,
        bool allowLinkLocal,
        out IPAddress address
    )
    {
        if (!IPAddress.TryParse(text, out address))
            return $"'{text}' is not a valid IP address.";

        if (address.AddressFamily != AddressFamily.InterNetworkV6 || address.IsIPv4MappedToIPv6)
            return $"'{text}' is not an IPv6 prefix.";

        if (address.IsIPv6Multicast)
            return $"'{text}' is a multicast address and cannot be advertised as a prefix.";

        if (!allowLinkLocal && address.IsIPv6LinkLocal)
            return $"'{text}' is a link-local prefix, which must not be advertised.";

        return null;
    }

    /// <summary>
    ///     This method clears every bit of an IPv6 address after the first
    ///     <paramref name="length" /> bits.
    /// </summary>
    private static IPAddress Mask(IPAddress address, int length)
    {
        byte[] bytes = address.GetAddressBytes();

        for (int index = 0; index < bytes.Length; index++)
        {
            int keptBits = Math.Clamp(length - index * 8, 0, 8);
            bytes[index] &= (byte)(0xFF << (8 - keptBits));
        }

        return new IPAddress(bytes);
    }
}
