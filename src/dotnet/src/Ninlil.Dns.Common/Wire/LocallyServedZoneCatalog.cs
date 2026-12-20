// Define our namespace.
namespace Ninlil.Dns.Common.Wire;

/// <summary>
///     Provides the locally served names that form the resolver's built-in negative trust anchors.
///     Reverse zones are separate so a reverse lookup policy can leave special-use names alone.
/// </summary>
public static class LocallyServedZoneCatalog
{
    /// <summary>
    ///     The local namespaces home.arpa (RFC 8375), resolver.arpa (RFC 9462), service.arpa
    ///     (RFC 9665) and internal (reserved by ICANN for private use).
    /// </summary>
    public static IReadOnlyList<string> SpecialUseNames { get; } =
    ["home.arpa", "resolver.arpa", "service.arpa", "internal"];

    /// <summary>
    ///     The IPv4 and IPv6 reverse zones from RFC 6303 §4 and the shared address space
    ///     from RFC 7793.
    /// </summary>
    public static IReadOnlyList<string> ReverseZones { get; } = BuildReverseZones();

    private static readonly ZoneIndex reverse = new(ReverseZones);
    private static readonly ZoneIndex special = new(SpecialUseNames);

    /// <summary>Returns whether the name is at or below a locally served reverse zone.</summary>
    public static bool CoversReverseZone(DnsName name) => TryGetReverseZone(name, out _);

    /// <summary>Finds the enclosing reverse zone whose apex owns the SOA for a local name error.</summary>
    public static bool TryGetReverseZone(DnsName name, out DnsName zone) =>
        reverse.TryFind(name, out zone);

    /// <summary>Returns whether the name is at or below one of the special-use names.</summary>
    public static bool IsSpecialUseName(DnsName name) => special.TryFind(name, out _);

    private static IReadOnlyList<string> BuildReverseZones()
    {
        List<string> domains = ["10.in-addr.arpa"];

        // RFC 6303 §4.1: RFC 1918 172.16.0.0/12.
        domains.AddRange(Enumerable.Range(16, 16).Select(octet => $"{octet}.172.in-addr.arpa"));
        domains.AddRange([
            "168.192.in-addr.arpa",
            "0.in-addr.arpa",
            "127.in-addr.arpa",
            "254.169.in-addr.arpa",
            "2.0.192.in-addr.arpa",
            "100.51.198.in-addr.arpa",
            "113.0.203.in-addr.arpa",
            "255.255.255.255.in-addr.arpa",
        ]);

        // RFC 7793: 100.64.0.0/10 is 64.100.in-addr.arpa through 127.100.in-addr.arpa.
        domains.AddRange(Enumerable.Range(64, 64).Select(octet => $"{octet}.100.in-addr.arpa"));

        // RFC 6303 §4.3 to §4.6. The first two are the 32-nibble reverse names of :: and ::1.
        domains.AddRange([
            string.Concat(Enumerable.Repeat("0.", 32)) + "ip6.arpa",
            "1." + string.Concat(Enumerable.Repeat("0.", 31)) + "ip6.arpa",
            "d.f.ip6.arpa",
            "8.e.f.ip6.arpa",
            "9.e.f.ip6.arpa",
            "a.e.f.ip6.arpa",
            "b.e.f.ip6.arpa",
            "8.b.d.0.1.0.0.2.ip6.arpa",
        ]);

        return domains.AsReadOnly();
    }

    /// <summary>
    ///     Tests whole DNS labels without allocating parent names. Only suffix lengths that
    ///     occur in the catalog need a hash lookup, even for a long IPv6 reverse name.
    /// </summary>
    private sealed class ZoneIndex
    {
        private readonly HashSet<DnsName> zones;
        private readonly int[] lengths;

        /// <summary>Parses the fixed list once for all resolver queries.</summary>
        public ZoneIndex(IReadOnlyList<string> names)
        {
            zones = new HashSet<DnsName>(names.Select(DnsName.Parse), DnsNameComparer.Instance);
            lengths = zones.Select(zone => zone.Labels.Count).Distinct().Order().ToArray();
        }

        /// <summary>Includes the apex itself, where no leading labels need to be skipped.</summary>
        public bool TryFind(DnsName name, out DnsName zone)
        {
            HashSet<DnsName>.AlternateLookup<DnsNameSuffix> lookup =
                zones.GetAlternateLookup<DnsNameSuffix>();
            foreach (int length in lengths)
            {
                int skip = name.Labels.Count - length;
                if (skip < 0)
                    break;
                if (lookup.TryGetValue(new DnsNameSuffix(name, skip), out zone))
                    return true;
            }

            zone = null;
            return false;
        }
    }
}
