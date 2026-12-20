// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports query outcomes in one UTC bucket.</summary>
/// <param name="BucketStartUtc">The UTC bucket start.</param>
/// <param name="Total">The number of answers.</param>
/// <param name="Blocked">The number blocked by policy.</param>
/// <param name="Cached">The number served from cache.</param>
public sealed record DnsStatisticsPoint(
    DateTimeOffset BucketStartUtc,
    long Total,
    long Blocked,
    long Cached
);
