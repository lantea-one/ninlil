// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports timing for one upstream and UTC bucket.</summary>
/// <param name="BucketStartUtc">The UTC bucket start.</param>
/// <param name="AverageLatencyMicroseconds">The mean elapsed time across measured queries.</param>
/// <param name="Count">The number of measured queries.</param>
public sealed record DnsUpstreamPoint(
    DateTimeOffset BucketStartUtc,
    double AverageLatencyMicroseconds,
    long Count
);
