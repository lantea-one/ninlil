// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports timing for one upstream over a time range.</summary>
/// <param name="Name">The upstream label.</param>
/// <param name="AverageLatencyMicroseconds">The mean elapsed time across measured queries.</param>
/// <param name="Count">The number of measured queries.</param>
/// <param name="Series">The populated buckets from oldest to newest.</param>
public sealed record DnsUpstreamStatistics(
    string Name,
    double? AverageLatencyMicroseconds,
    long Count,
    IReadOnlyList<DnsUpstreamPoint> Series
);
