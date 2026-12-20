using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Repository;

/// <summary>
///     This class implements <see cref="IMetricRepository" /> against
///     <see cref="NinlilDnsContext" />.
/// </summary>
/// <param name="context">The database context to operate against.</param>
public class MetricRepository(NinlilDnsContext context)
    : EntityFrameworkRepositoryBase<MetricEntity>(context),
        IMetricRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<MetricEntity>> QueryAsync(
        string category,
        string name,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken stoppingToken = default
    ) =>
        await Set.Where(metric =>
                metric.Category == category
                && metric.Name == name
                && metric.TimestampUtc >= fromUtc
                && metric.TimestampUtc <= toUtc
            )
            .OrderBy(metric => metric.TimestampUtc)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public Task AddAsync(
        IReadOnlyCollection<MetricIncrement> increments,
        CancellationToken stoppingToken = default
    )
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IEnumerable<MetricEntity> rows = increments
            .GroupBy(item =>
                (item.NodeId, item.Category, item.Name, item.BucketSeconds, item.TimestampUtc)
            )
            .Select(group => new MetricEntity
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = now,
                NodeId = group.Key.NodeId,
                Category = group.Key.Category,
                Name = group.Key.Name,
                BucketSeconds = group.Key.BucketSeconds,
                TimestampUtc = group.Key.TimestampUtc.ToUniversalTime(),
                Value = group.Sum(item => item.Delta),
            });
        return RelationalRollupUpsert.WriteAsync(
            Context,
            rows,
            Match,
            IncrementAsync,
            stoppingToken
        );
    }

    /// <inheritdoc />
    public Task SetAsync(
        IReadOnlyCollection<MetricSample> samples,
        CancellationToken stoppingToken = default
    )
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IEnumerable<MetricEntity> rows = samples
            .GroupBy(item =>
                (item.NodeId, item.Category, item.Name, item.BucketSeconds, item.TimestampUtc)
            )
            .Select(group => new MetricEntity
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = now,
                NodeId = group.Key.NodeId,
                Category = group.Key.Category,
                Name = group.Key.Name,
                BucketSeconds = group.Key.BucketSeconds,
                TimestampUtc = group.Key.TimestampUtc.ToUniversalTime(),
                Value = group.Last().Value,
            });
        return RelationalRollupUpsert.WriteAsync(Context, rows, Match, ReplaceAsync, stoppingToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MetricSeriesPoint>> ListSeriesAsync(
        string category,
        string namePrefix,
        int bucketSeconds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        Guid? nodeId,
        MetricAggregateEnum aggregate,
        CancellationToken stoppingToken = default
    )
    {
        bool takeMaximum = aggregate == MetricAggregateEnum.Max;
        return await SelectBuckets(category, namePrefix, bucketSeconds, fromUtc, toUtc, nodeId)
            .GroupBy(row => new { row.TimestampUtc, row.Name })
            .OrderBy(group => group.Key.TimestampUtc)
            .ThenBy(group => group.Key.Name)
            .Select(group => new MetricSeriesPoint(
                group.Key.Name,
                group.Key.TimestampUtc,
                takeMaximum ? group.Max(row => row.Value) : group.Sum(row => row.Value)
            ))
            .ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MetricTotal>> SumByNameAsync(
        string category,
        string namePrefix,
        int bucketSeconds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        Guid? nodeId,
        CancellationToken stoppingToken = default
    ) =>
        await SelectBuckets(category, namePrefix, bucketSeconds, fromUtc, toUtc, nodeId)
            .GroupBy(row => row.Name)
            .Select(group => new MetricTotal(group.Key, group.Sum(row => row.Value)))
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> ListNodeIdsAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken stoppingToken = default
    )
    {
        fromUtc = fromUtc.ToUniversalTime();
        toUtc = toUtc.ToUniversalTime();
        return await Set.Where(row =>
                row.BucketSeconds > 0 && row.TimestampUtc >= fromUtc && row.TimestampUtc < toUtc
            )
            .Select(row => row.NodeId)
            .Distinct()
            .ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<long> DeleteOlderThanAsync(
        int bucketSeconds,
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    )
    {
        cutoffUtc = cutoffUtc.ToUniversalTime();
        return await Set.Where(row =>
                row.BucketSeconds == bucketSeconds && row.TimestampUtc < cutoffUtc
            )
            .ExecuteDeleteAsync(stoppingToken);
    }

    private IQueryable<MetricEntity> SelectBuckets(
        string category,
        string namePrefix,
        int bucketSeconds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        Guid? nodeId
    )
    {
        fromUtc = fromUtc.ToUniversalTime();
        toUtc = toUtc.ToUniversalTime();
        IQueryable<MetricEntity> rows = Set.Where(row =>
            row.Category == category
            && row.BucketSeconds == bucketSeconds
            && row.TimestampUtc >= fromUtc
            && row.TimestampUtc < toUtc
        );
        if (nodeId is Guid node)
            rows = rows.Where(row => row.NodeId == node);
        // SQLite LIKE folds ASCII case even with a binary column collation.
        if (!string.IsNullOrEmpty(namePrefix))
            rows = rows.Where(row => row.Name.IndexOf(namePrefix) == 0);
        return rows;
    }

    private static IQueryable<MetricEntity> Match(NinlilDnsContext writer, MetricEntity row) =>
        writer.Metrics.Where(item =>
            item.NodeId == row.NodeId
            && item.Category == row.Category
            && item.Name == row.Name
            && item.BucketSeconds == row.BucketSeconds
            && item.TimestampUtc == row.TimestampUtc
        );

    private static Task<int> IncrementAsync(
        IQueryable<MetricEntity> existing,
        MetricEntity row,
        CancellationToken stoppingToken
    ) =>
        existing.ExecuteUpdateAsync(
            setters => setters.SetProperty(item => item.Value, item => item.Value + row.Value),
            stoppingToken
        );

    private static Task<int> ReplaceAsync(
        IQueryable<MetricEntity> existing,
        MetricEntity row,
        CancellationToken stoppingToken
    ) =>
        existing.ExecuteUpdateAsync(
            setters => setters.SetProperty(item => item.Value, row.Value),
            stoppingToken
        );
}
