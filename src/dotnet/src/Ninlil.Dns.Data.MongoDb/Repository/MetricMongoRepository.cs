using MongoDB.Driver;
using MongoDB.Driver.Linq;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>
///     This class implements <see cref="IMetricRepository" /> against MongoDB.
/// </summary>
/// <param name="context">The context to read collections from.</param>
/// <param name="changeTracker">The change tracker to stage writes onto.</param>
public class MetricMongoRepository(NinlilDnsMongoContext context, MongoChangeTracker changeTracker)
    : MongoRepositoryBase<MetricEntity>(context.Metrics, changeTracker),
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
        await Collection
            .Find(metric =>
                metric.Category == category
                && metric.Name == name
                && metric.TimestampUtc >= fromUtc
                && metric.TimestampUtc <= toUtc
            )
            .SortBy(metric => metric.TimestampUtc)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public Task AddAsync(
        IReadOnlyCollection<MetricIncrement> increments,
        CancellationToken stoppingToken = default
    )
    {
        context.EnsureWritable("increment statistics counters");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return MongoRollupUpsert.WriteAsync(
            Collection,
            increments
                .GroupBy(item =>
                    (item.NodeId, item.Category, item.Name, item.BucketSeconds, item.TimestampUtc)
                )
                .Select(group =>
                    Upsert(
                        group.Key.NodeId,
                        group.Key.Category,
                        group.Key.Name,
                        group.Key.BucketSeconds,
                        group.Key.TimestampUtc,
                        Builders<MetricEntity>.Update.Inc(
                            row => row.Value,
                            group.Sum(item => item.Delta)
                        ),
                        now
                    )
                ),
            stoppingToken
        );
    }

    /// <inheritdoc />
    public Task SetAsync(
        IReadOnlyCollection<MetricSample> samples,
        CancellationToken stoppingToken = default
    )
    {
        context.EnsureWritable("replace statistics gauges");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return MongoRollupUpsert.WriteAsync(
            Collection,
            samples
                .GroupBy(item =>
                    (item.NodeId, item.Category, item.Name, item.BucketSeconds, item.TimestampUtc)
                )
                .Select(group =>
                    Upsert(
                        group.Key.NodeId,
                        group.Key.Category,
                        group.Key.Name,
                        group.Key.BucketSeconds,
                        group.Key.TimestampUtc,
                        Builders<MetricEntity>.Update.Set(row => row.Value, group.Last().Value),
                        now
                    )
                ),
            stoppingToken
        );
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
        IQueryable<IGrouping<SeriesBucket, MetricEntity>> groups = SelectBuckets(
                category,
                namePrefix,
                bucketSeconds,
                fromUtc,
                toUtc,
                nodeId
            )
            .GroupBy(row => new SeriesBucket(row.Name, row.TimestampUtc));
        IQueryable<MetricSeriesPoint> points =
            aggregate == MetricAggregateEnum.Max
                ? groups.Select(group => new MetricSeriesPoint(
                    group.Key.Name,
                    group.Key.TimestampUtc,
                    group.Max(row => row.Value)
                ))
                : groups.Select(group => new MetricSeriesPoint(
                    group.Key.Name,
                    group.Key.TimestampUtc,
                    group.Sum(row => row.Value)
                ));
        return await points
            .OrderBy(row => row.TimestampUtc)
            .ThenBy(row => row.Name)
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
        return await Collection
            .AsQueryable()
            .Where(row =>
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
        context.EnsureWritable("delete expired statistics rollups");
        cutoffUtc = cutoffUtc.ToUniversalTime();
        return (
            await Collection.DeleteManyAsync(
                row => row.BucketSeconds == bucketSeconds && row.TimestampUtc < cutoffUtc,
                stoppingToken
            )
        ).DeletedCount;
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
        IQueryable<MetricEntity> rows = Collection
            .AsQueryable()
            .Where(row =>
                row.Category == category
                && row.BucketSeconds == bucketSeconds
                && row.TimestampUtc >= fromUtc
                && row.TimestampUtc < toUtc
            );
        if (nodeId is Guid node)
            rows = rows.Where(row => row.NodeId == node);
        if (!string.IsNullOrEmpty(namePrefix))
            rows = rows.Where(row => row.Name.StartsWith(namePrefix));
        return rows;
    }

    private static UpdateOneModel<MetricEntity> Upsert(
        Guid node,
        string category,
        string name,
        int bucketSeconds,
        DateTimeOffset timestamp,
        UpdateDefinition<MetricEntity> write,
        DateTimeOffset now
    )
    {
        DateTimeOffset start = timestamp.ToUniversalTime();
        FilterDefinition<MetricEntity> filter = Builders<MetricEntity>.Filter.Where(row =>
            row.NodeId == node
            && row.Category == category
            && row.Name == name
            && row.BucketSeconds == bucketSeconds
            && row.TimestampUtc == start
        );
        UpdateDefinition<MetricEntity> insertIdentity = Builders<MetricEntity>
            .Update.SetOnInsert(row => row.Id, Guid.NewGuid())
            .SetOnInsert(row => row.CreatedAtUtc, now);
        return new UpdateOneModel<MetricEntity>(
            filter,
            Builders<MetricEntity>.Update.Combine(insertIdentity, write)
        )
        {
            IsUpsert = true,
        };
    }

    /// <summary>Identifies a chart bucket across nodes that wrote the same series.</summary>
    private sealed record SeriesBucket(string Name, DateTimeOffset TimestampUtc);
}
