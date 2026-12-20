using MongoDB.Driver;
using MongoDB.Driver.Linq;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>Writes hourly top-list counts and aggregates them in MongoDB before applying the limit.</summary>
public sealed class DnsQueryTopItemMongoRepository(NinlilDnsMongoContext context)
    : IDnsQueryTopItemRepository
{
    /// <inheritdoc />
    public Task AddAsync(
        IReadOnlyCollection<DnsQueryTopIncrement> increments,
        CancellationToken stoppingToken = default
    )
    {
        context.EnsureWritable("increment DNS top-list counters");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return MongoRollupUpsert.WriteAsync(
            context.DnsQueryTopItems,
            increments
                .GroupBy(item => (item.NodeId, item.BucketStartUtc, item.Kind, item.Key))
                .Select(group =>
                    Upsert(
                        group.Key.NodeId,
                        group.Key.BucketStartUtc,
                        group.Key.Kind,
                        group.Key.Key,
                        group.Sum(item => item.Count),
                        now
                    )
                ),
            stoppingToken
        );
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DnsQueryTopItem>> TopAsync(
        DnsQueryTopKindEnum kind,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        int take,
        Guid? nodeId,
        CancellationToken stoppingToken = default
    )
    {
        if (take <= 0)
            return [];
        IQueryable<DnsQueryTopItemEntity> rows = context
            .DnsQueryTopItems.AsQueryable()
            .Where(row =>
                row.Kind == kind && row.BucketStartUtc >= fromUtc && row.BucketStartUtc < toUtc
            );
        if (nodeId is Guid node)
            rows = rows.Where(row => row.NodeId == node);
        return await rows.GroupBy(row => row.Key)
            .Select(group => new DnsQueryTopItem(group.Key, group.Sum(row => row.Count)))
            .OrderByDescending(row => row.Count)
            .ThenBy(row => row.Key)
            .Take(take)
            .ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<long> DeleteOlderThanAsync(
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    )
    {
        context.EnsureWritable("delete expired DNS top-list buckets");
        return (
            await context.DnsQueryTopItems.DeleteManyAsync(
                row => row.BucketStartUtc < cutoffUtc,
                stoppingToken
            )
        ).DeletedCount;
    }

    private static UpdateOneModel<DnsQueryTopItemEntity> Upsert(
        Guid node,
        DateTimeOffset start,
        DnsQueryTopKindEnum kind,
        string key,
        long count,
        DateTimeOffset now
    )
    {
        FilterDefinition<DnsQueryTopItemEntity> filter =
            Builders<DnsQueryTopItemEntity>.Filter.Where(row =>
                row.NodeId == node
                && row.BucketStartUtc == start
                && row.Kind == kind
                && row.Key == key
            );
        UpdateDefinition<DnsQueryTopItemEntity> update = Builders<DnsQueryTopItemEntity>
            .Update.SetOnInsert(row => row.Id, Guid.NewGuid())
            .SetOnInsert(row => row.CreatedAtUtc, now)
            .Inc(row => row.Count, count);
        return new UpdateOneModel<DnsQueryTopItemEntity>(filter, update) { IsUpsert = true };
    }
}
