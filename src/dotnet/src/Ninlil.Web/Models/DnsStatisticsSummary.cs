// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports the dashboard totals for a range.</summary>
/// <param name="TotalQueries">The number of answers.</param>
/// <param name="BlockedQueries">The answers blocked by policy.</param>
/// <param name="CachedQueries">The answers served from cache.</param>
/// <param name="NxDomainQueries">The answers reporting NXDOMAIN.</param>
/// <param name="ServFailQueries">The answers reporting SERVFAIL.</param>
/// <param name="AverageLatencyMicroseconds">The mean elapsed time, or null with no timings.</param>
public sealed record DnsStatisticsSummary(
    long TotalQueries,
    long BlockedQueries,
    long CachedQueries,
    long NxDomainQueries,
    long ServFailQueries,
    double? AverageLatencyMicroseconds
);
