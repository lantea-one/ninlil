using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Enum;

// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>
///     This interface extends <see cref="IRepository{TEntity}" /> with the time-range query the
///     dashboard charts use to plot a metric over time.
/// </summary>
public interface IMetricRepository : IRepository<MetricEntity>
{
    /// <summary>
    ///     This method lists every sample of a named metric within a time range.
    /// </summary>
    /// <param name="category">The metric's category, such as <c>"dns"</c>.</param>
    /// <param name="name">The metric's name, such as <c>"queries.answered.cache"</c>.</param>
    /// <param name="fromUtc">The inclusive start of the time range to search.</param>
    /// <param name="toUtc">The inclusive end of the time range to search.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>The matching samples, ordered from oldest to newest.</returns>
    Task<IReadOnlyList<MetricEntity>> QueryAsync(
        string category,
        string name,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken stoppingToken = default
    );

    /// <summary>Adds each delta atomically to its bucket, creating missing rows. Commits immediately.</summary>
    Task AddAsync(
        IReadOnlyCollection<MetricIncrement> increments,
        CancellationToken stoppingToken = default
    );

    /// <summary>Replaces each gauge value, creating missing rows. Commits immediately.</summary>
    Task SetAsync(
        IReadOnlyCollection<MetricSample> samples,
        CancellationToken stoppingToken = default
    );

    /// <summary>Reads buckets starting in [fromUtc, toUtc), ordered by time and name. A null node selects all nodes, and a null or empty prefix selects all names in the category.</summary>
    Task<IReadOnlyList<MetricSeriesPoint>> ListSeriesAsync(
        string category,
        string namePrefix,
        int bucketSeconds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        Guid? nodeId,
        MetricAggregateEnum aggregate,
        CancellationToken stoppingToken = default
    );

    /// <summary>Sums counter values by name in [fromUtc, toUtc). A null node selects all nodes, and a null or empty prefix selects all names in the category.</summary>
    Task<IReadOnlyList<MetricTotal>> SumByNameAsync(
        string category,
        string namePrefix,
        int bucketSeconds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        Guid? nodeId,
        CancellationToken stoppingToken = default
    );

    /// <summary>Lists nodes with rollup buckets starting in [fromUtc, toUtc).</summary>
    Task<IReadOnlyList<Guid>> ListNodeIdsAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken stoppingToken = default
    );

    /// <summary>Immediately removes buckets of the specified width that start before the cutoff.</summary>
    Task<long> DeleteOlderThanAsync(
        int bucketSeconds,
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    );
}
