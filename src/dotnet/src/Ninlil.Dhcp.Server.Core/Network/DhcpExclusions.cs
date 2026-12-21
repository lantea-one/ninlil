using System.Net;
using System.Net.Sockets;
using System.Numerics;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Network;

/// <summary>
///     Represents the distinct excluded addresses in a DHCP address pool. Closed
///     intervals allow allocation and statistics to handle large IPv6 ranges without enumerating them.
/// </summary>
public sealed class DhcpExclusions
{
    /// <summary>An inclusive range of address values in the pool's address family.</summary>
    private readonly record struct Interval(BigInteger Start, BigInteger End);

    private static readonly DhcpExclusions Empty = new(default, BigInteger.Zero, []);
    private readonly AddressFamily family;
    private readonly BigInteger poolEnd;
    private readonly IReadOnlyList<Interval> ranges;

    private DhcpExclusions(AddressFamily family, BigInteger poolEnd, IReadOnlyList<Interval> ranges)
    {
        this.family = family;
        this.poolEnd = poolEnd;
        this.ranges = ranges;
        Count = ranges.Aggregate(
            BigInteger.Zero,
            (total, range) => total + range.End - range.Start + 1
        );
    }

    /// <summary>The number of distinct excluded addresses inside the pool.</summary>
    public BigInteger Count { get; }

    /// <summary>Builds the exclusion set from the scope, clipping any imported ranges to its pool.</summary>
    public static DhcpExclusions ForScope(DhcpScopeEntity scope)
    {
        if (
            scope.Kind != DhcpScopeKindEnum.AddressAssignment
            || scope.ExcludedRanges is not { Count: > 0 }
        )
            return Empty;

        AddressFamily family = Family(scope.ProtocolVersion);
        if (
            !TryAddress(scope.RangeStartAddress, family, false, out IPAddress poolStart)
            || !TryAddress(scope.RangeEndAddress, family, false, out IPAddress poolEnd)
        )
            return Empty;

        BigInteger first = ToNumber(poolStart);
        BigInteger last = ToNumber(poolEnd);
        List<Interval> intervals = [];
        foreach (string entry in scope.ExcludedRanges)
        {
            if (!TryInterval(entry, family, out Interval interval, out _))
                continue;

            BigInteger start = BigInteger.Max(interval.Start, first);
            BigInteger end = BigInteger.Min(interval.End, last);
            if (start <= end)
                intervals.Add(new(start, end));
        }

        List<Interval> merged = [];
        foreach (Interval interval in intervals.OrderBy(range => range.Start))
        {
            if (merged.Count == 0 || interval.Start > merged[^1].End + 1)
            {
                merged.Add(interval);
                continue;
            }
            Interval previous = merged[^1];
            merged[^1] = new(previous.Start, BigInteger.Max(previous.End, interval.End));
        }
        return new(family, last, merged);
    }

    /// <summary>Validates and canonicalizes exclusions submitted for a scope.</summary>
    /// <returns>True when every exclusion lies inside an address pool of the same family.</returns>
    public static bool TryNormalize(
        DhcpScopeKindEnum kind,
        InternetProtocolVersionEnum protocolVersion,
        string poolStart,
        string poolEnd,
        IReadOnlyList<string> entries,
        out List<string> normalized,
        out string error
    )
    {
        normalized = [];
        error = null;
        if (entries is not { Count: > 0 })
            return true;
        if (kind != DhcpScopeKindEnum.AddressAssignment)
        {
            error = "'excludedRanges' applies only to address assignment scopes.";
            return false;
        }

        AddressFamily family = Family(protocolVersion);
        if (
            !TryAddress(poolStart, family, false, out IPAddress start)
            || !TryAddress(poolEnd, family, false, out IPAddress end)
        )
        {
            error = "'excludedRanges' requires a valid scope address range.";
            return false;
        }
        BigInteger lower = ToNumber(start);
        BigInteger upper = ToNumber(end);
        foreach (string entry in entries)
        {
            if (!TryInterval(entry, family, out Interval interval, out string canonical))
            {
                error =
                    $"'{entry}' in 'excludedRanges' must be an address or an ordered start-end range of the scope's address family.";
                return false;
            }
            if (interval.Start < lower || interval.End > upper)
            {
                error = $"'{entry}' in 'excludedRanges' must be inside the scope address range.";
                return false;
            }

            normalized.Add(canonical);
        }
        return true;
    }

    /// <summary>Indicates whether the address is in an excluded interval.</summary>
    public bool Contains(IPAddress address) => Find(address) >= 0;

    /// <summary>
    ///     Returns the supplied address if allowed, the first address after its excluded
    ///     interval otherwise, or null when that interval reaches the end of the pool.
    /// </summary>
    public IPAddress NextAllowed(IPAddress address)
    {
        int index = Find(address);
        if (index < 0)
            return address;

        BigInteger next = ranges[index].End + 1;
        if (next > poolEnd)
            return null;

        return FromNumber(next, family);
    }

    /// <summary>
    ///     Enumerates allowed addresses in ascending order between the inclusive bounds.
    ///     Callers can limit the number of candidates they inspect.
    /// </summary>
    public IEnumerable<IPAddress> EnumerateAllowed(IPAddress start, IPAddress end)
    {
        if (start is null || end?.AddressFamily != start.AddressFamily)
            yield break;

        BigInteger current = ToNumber(start);
        BigInteger limit = ToNumber(end);
        while (current <= limit)
        {
            IPAddress address = NextAllowed(FromNumber(current, start.AddressFamily));
            if (address is null)
                yield break;

            current = ToNumber(address);
            if (current > limit)
                yield break;
            yield return address;
            current++;
        }
    }

    private static IPAddress FromNumber(BigInteger value, AddressFamily family) =>
        family == AddressFamily.InterNetwork
            ? Dhcpv4NetworkHelper.FromUInt32((uint)value)
            : Dhcpv6NetworkHelper.FromBigInteger(value);

    private int Find(IPAddress address)
    {
        if (ranges.Count == 0 || address?.AddressFamily != family)
            return -1;

        BigInteger value = ToNumber(address);
        int lower = 0;
        int upper = ranges.Count - 1;
        while (lower <= upper)
        {
            int middle = lower + (upper - lower) / 2;
            Interval interval = ranges[middle];
            if (value < interval.Start)
                upper = middle - 1;
            else if (value > interval.End)
                lower = middle + 1;
            else
                return middle;
        }
        return -1;
    }

    private static bool TryInterval(
        string entry,
        AddressFamily family,
        out Interval interval,
        out string canonical
    )
    {
        interval = default;
        canonical = null;
        if (string.IsNullOrWhiteSpace(entry))
            return false;

        string[] parts = entry.Split('-', 2, StringSplitOptions.TrimEntries);
        if (
            !TryAddress(parts[0], family, true, out IPAddress start)
            || !TryAddress(parts[^1], family, true, out IPAddress end)
        )
            return false;

        BigInteger first = ToNumber(start);
        BigInteger last = ToNumber(end);
        if (first > last)
            return false;

        interval = new(first, last);
        canonical = first == last ? start.ToString() : $"{start}-{end}";
        return true;
    }

    private static bool TryAddress(
        string value,
        AddressFamily family,
        bool strict,
        out IPAddress address
    ) =>
        IPAddress.TryParse(value, out address)
        && address.AddressFamily == family
        && (
            family == AddressFamily.InterNetwork
                ? !strict || address.ToString() == value
                : !address.IsIPv4MappedToIPv6 && !value.Contains('%')
        );

    private static AddressFamily Family(InternetProtocolVersionEnum protocolVersion) =>
        protocolVersion == InternetProtocolVersionEnum.IPv6
            ? AddressFamily.InterNetworkV6
            : AddressFamily.InterNetwork;

    private static BigInteger ToNumber(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork
            ? Dhcpv4NetworkHelper.ToUInt32(address)
            : Dhcpv6NetworkHelper.ToBigInteger(address);
}
