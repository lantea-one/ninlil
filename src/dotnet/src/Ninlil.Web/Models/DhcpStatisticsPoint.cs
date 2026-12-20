// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports DHCP traffic and lease samples in one UTC bucket.</summary>
/// <param name="BucketStartUtc">The UTC bucket start.</param>
/// <param name="Received">Message counts by received type.</param>
/// <param name="Sent">Message counts by sent type, including NONE for no reply.</param>
/// <param name="RelayRequestsForwarded">The number of requests forwarded.</param>
/// <param name="RelayRepliesForwarded">The number of replies forwarded.</param>
/// <param name="RelayDropped">The number of messages dropped by the relay.</param>
/// <param name="ActiveLeases">The active lease sample, or null when no sample was recorded.</param>
/// <param name="ActiveLeasesByScope">The sampled active lease counts by scope.</param>
public sealed record DhcpStatisticsPoint(
    DateTimeOffset BucketStartUtc,
    IReadOnlyList<StatisticsCount> Received,
    IReadOnlyList<StatisticsCount> Sent,
    long RelayRequestsForwarded,
    long RelayRepliesForwarded,
    long RelayDropped,
    long? ActiveLeases,
    IReadOnlyList<DhcpScopeLeasePoint> ActiveLeasesByScope
);
