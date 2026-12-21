using System.Collections.Frozen;
using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>Holds the complete forward and reverse answers for a single hosts-file reload.</summary>
public sealed class HostsFileTable
{
    private readonly FrozenDictionary<DnsName, IPAddress[]> addresses;
    private readonly FrozenDictionary<IPAddress, DnsName> firstNames;

    private HostsFileTable(
        FrozenDictionary<DnsName, IPAddress[]> addresses,
        FrozenDictionary<IPAddress, DnsName> firstNames,
        uint timeToLiveSeconds,
        bool limited
    )
    {
        this.addresses = addresses;
        this.firstNames = firstNames;
        TimeToLiveSeconds = timeToLiveSeconds;
        Limited = limited;
    }

    internal bool Limited { get; }

    /// <summary>The TTL that applies to every response from this snapshot.</summary>
    public uint TimeToLiveSeconds { get; }

    /// <summary>Returns the distinct addresses for the name in input order.</summary>
    public IReadOnlyList<IPAddress> GetAddresses(DnsName name) =>
        addresses.TryGetValue(name, out IPAddress[] matches)
            ? Array.ConvertAll(matches, CopyAddress)
            : [];

    /// <summary>Returns the first name for the address, or null when the address has no entry.</summary>
    public DnsName GetFirstName(IPAddress address) =>
        firstNames.TryGetValue(address, out DnsName name) ? CopyName(name) : null;

    /// <summary>Builds a snapshot from entries in configured path, file and line order.</summary>
    /// <param name="entries">The ordered address and name pairs produced by the parser.</param>
    /// <param name="expandDomain">A domain suffix to apply to bare names, or empty to disable expansion.</param>
    /// <param name="timeToLiveSeconds">The TTL for answers produced by this snapshot.</param>
    public static HostsFileTable Create(
        IEnumerable<HostsFileEntry> entries,
        string expandDomain = "",
        uint timeToLiveSeconds = 60
    )
    {
        Dictionary<DnsName, List<IPAddress>> addresses = [];
        Dictionary<IPAddress, DnsName> firstNames = [];
        foreach (HostsFileEntry entry in entries)
        {
            IPAddress address = CopyAddress(entry.Address);
            DnsName name = CopyName(entry.Name);
            AddAddress(name, address);
            DnsName target = name;

            if (
                entry.IsBareName
                && !string.IsNullOrEmpty(expandDomain)
                && DnsName.TryParse($"{name}{expandDomain}", out DnsName expanded)
            )
            {
                AddAddress(expanded, address);
                target = expanded;
            }
            firstNames.TryAdd(address, target);
        }

        // A compressed owner plus the record header and data occupies 16 bytes
        // for A or 28 for AAAA. Bound each family independently before a lookup
        // allocates its response, leaving space in the 65535-byte TCP frame for
        // the question and additional records.
        bool limited = false;
        IPAddress[] DistinctAddresses(List<IPAddress> values)
        {
            if (values.Count == 1)
                return [values[0]];
            int v4 = 0,
                v6 = 0;
            List<IPAddress> result = [];
            foreach (IPAddress value in values.Distinct())
            {
                if (value.AddressFamily == AddressFamily.InterNetwork ? ++v4 > 4000 : ++v6 > 2048)
                    limited = true;
                else
                    result.Add(value);
            }
            return result.ToArray();
        }

        var forward = addresses.ToFrozenDictionary(
            pair => pair.Key,
            pair => DistinctAddresses(pair.Value)
        );
        return new(forward, firstNames.ToFrozenDictionary(), timeToLiveSeconds, limited);

        void AddAddress(DnsName name, IPAddress address)
        {
            if (!addresses.TryGetValue(name, out List<IPAddress> matches))
            {
                matches = [];
                addresses.Add(name, matches);
            }
            matches.Add(address);
        }
    }

    // Copy mutable address objects and label arrays at the boundary so the dictionary
    // keys and response data cannot be changed by the producer or by a reader.
    private static IPAddress CopyAddress(IPAddress address) => new(address.GetAddressBytes());

    private static DnsName CopyName(DnsName name) =>
        new(name.Labels.Select(label => (byte[])label.Clone()).ToArray());
}
