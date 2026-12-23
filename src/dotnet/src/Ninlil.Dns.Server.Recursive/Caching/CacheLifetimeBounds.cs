using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Recursive.Caching;

/// <summary>
///     Store-time policy shared by the recursive and forwarding caches. Zero disables
///     each bound independently. Protocol and signature limits apply after this policy.
/// </summary>
public readonly struct CacheLifetimeBounds
{
    /// <summary>The largest supported override, matching the positive cache lifetime limit.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromDays(7);

    private readonly uint minimum;
    private readonly uint maximum;

    /// <summary>Invalid file or environment settings leave the original TTLs in effect.</summary>
    public CacheLifetimeBounds(TimeSpan minimum, TimeSpan maximum)
    {
        if (!IsValid(minimum, maximum))
            return;
        this.minimum = (uint)minimum.TotalSeconds;
        this.maximum = (uint)maximum.TotalSeconds;
    }

    /// <summary>Checks the whole-second settings before a configuration write.</summary>
    public static bool IsValid(TimeSpan minimum, TimeSpan maximum) =>
        minimum >= TimeSpan.Zero
        && minimum <= Limit
        && minimum.Ticks % TimeSpan.TicksPerSecond == 0
        && maximum >= TimeSpan.Zero
        && maximum <= Limit
        && maximum.Ticks % TimeSpan.TicksPerSecond == 0
        && (maximum == TimeSpan.Zero || minimum <= maximum);

    /// <summary>Floor to carry with a shared answer whose SOA data stays unchanged.</summary>
    public uint MinimumSeconds => minimum;

    /// <summary>
    ///     Keep the ceiling but never extend signed data beyond its received TTL (RFC 4035 §5.3.3).
    /// </summary>
    public CacheLifetimeBounds WithoutMinimum() =>
        new(TimeSpan.Zero, TimeSpan.FromSeconds(maximum));

    /// <summary>Whether the cache needs a copy with adjusted record TTLs.</summary>
    public bool Enabled => minimum != 0 || maximum != 0;

    /// <summary>Preserves zero TTLs because they belong to the current exchange only.</summary>
    public uint Apply(uint seconds) =>
        seconds == 0 ? 0 : Math.Clamp(seconds, minimum, maximum == 0 ? uint.MaxValue : maximum);

    /// <summary>
    ///     Adjust the cached copy only. A floor cannot raise a record beyond the entry's
    ///     remaining signature or negative-answer limit. OPT carries flags in the TTL field.
    /// </summary>
    public DnsResourceRecord Adjust(DnsResourceRecord record, uint lifetime)
    {
        if (!Enabled || record.Type == DnsResourceRecordTypeEnum.Opt)
            return record;
        uint ttl = Apply(record.TimeToLive);
        if (ttl > record.TimeToLive)
            ttl = Math.Min(ttl, lifetime);
        return ttl == record.TimeToLive
            ? record
            : new(record.Name, record.Type, record.Class, ttl, record.Data);
    }
}
