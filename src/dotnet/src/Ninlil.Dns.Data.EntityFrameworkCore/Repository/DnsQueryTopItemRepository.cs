using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Repository;

/// <summary>Stores and aggregates hourly top-list counts using the shared relational model.</summary>
public sealed class DnsQueryTopItemRepository(NinlilDnsContext context) : IDnsQueryTopItemRepository
{
    /// <inheritdoc />
    public Task AddAsync(
        IReadOnlyCollection<DnsQueryTopIncrement> increments,
        CancellationToken stoppingToken = default
    )
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IEnumerable<DnsQueryTopItemEntity> rows = increments
            .GroupBy(item => (item.NodeId, item.BucketStartUtc, item.Kind, item.Key))
            .Select(group => new DnsQueryTopItemEntity
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = now,
                NodeId = group.Key.NodeId,
                BucketStartUtc = group.Key.BucketStartUtc.ToUniversalTime(),
                Kind = group.Key.Kind,
                Key = group.Key.Key,
                Count = group.Sum(item => item.Count),
            });
        return RelationalRollupUpsert.WriteAsync(
            context,
            rows,
            Match,
            IncrementAsync,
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
        IQueryable<DnsQueryTopItemEntity> rows = context.DnsQueryTopItems.Where(row =>
            row.Kind == kind && row.BucketStartUtc >= fromUtc && row.BucketStartUtc < toUtc
        );
        if (nodeId is Guid node)
            rows = rows.Where(row => row.NodeId == node);
        return await rows.GroupBy(row => row.Key)
            .Select(group => new { Key = group.Key, Count = group.Sum(row => row.Count) })
            .OrderByDescending(row => row.Count)
            .ThenBy(row => row.Key)
            .Take(take)
            .Select(row => new DnsQueryTopItem(row.Key, row.Count))
            .ToListAsync(stoppingToken);
    }

    /// <inheritdoc />
    public async Task<long> DeleteOlderThanAsync(
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    ) =>
        await context
            .DnsQueryTopItems.Where(row => row.BucketStartUtc < cutoffUtc)
            .ExecuteDeleteAsync(stoppingToken);

    private static IQueryable<DnsQueryTopItemEntity> Match(
        NinlilDnsContext writer,
        DnsQueryTopItemEntity row
    ) =>
        writer.DnsQueryTopItems.Where(item =>
            item.NodeId == row.NodeId
            && item.Kind == row.Kind
            && item.Key == row.Key
            && item.BucketStartUtc == row.BucketStartUtc
        );

    private static Task<int> IncrementAsync(
        IQueryable<DnsQueryTopItemEntity> existing,
        DnsQueryTopItemEntity row,
        CancellationToken stoppingToken
    ) =>
        existing.ExecuteUpdateAsync(
            setters => setters.SetProperty(item => item.Count, item => item.Count + row.Count),
            stoppingToken
        );
}
