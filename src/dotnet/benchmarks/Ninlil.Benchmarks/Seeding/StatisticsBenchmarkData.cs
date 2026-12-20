using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EngineHosts;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.MongoDb;

// Define our namespace.
namespace Ninlil.Benchmarks.Seeding;

/// <summary>Seeds the statistics benchmark's two-node history on demand.</summary>
public static class StatisticsBenchmarkData
{
    private const string Marker = "statistics-seed-complete.bench.";
    private static readonly Guid SecondNode = new("0cb53cab-54c9-45a5-a39d-5ecd52fdb0b7");

    /// <summary>The fixed node selected by the single-node benchmark cases.</summary>
    public static readonly Guid FirstNode = new("33476d0f-8650-42e4-8b70-dda2ea53c98a");

    /// <summary>
    ///     Loads or seeds the rollup data and returns the last complete hour boundary of the query log.
    /// </summary>
    public static async Task<DateTimeOffset> EnsureSeededAsync(
        EngineDatabase database,
        BenchmarkScaleEnum scale,
        TextWriter log
    )
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IZoneRepository zones = scope.ServiceProvider.GetRequiredService<IZoneRepository>();
        ZoneEntity seed =
            await zones.FindByNameAsync(BenchmarkDataSet.MarkerZoneName)
            ?? throw new InvalidOperationException("Seed the benchmark database first.");
        DateTimeOffset end = new(
            seed.CreatedAtUtc.UtcTicks - seed.CreatedAtUtc.UtcTicks % TimeSpan.TicksPerHour,
            TimeSpan.Zero
        );
        if (await zones.FindByNameAsync(Marker) is not null)
            return end;

        // Clean up only the reserved nodes so an interrupted seed can be retried without
        // resetting the million-row query log or the other benchmark tables.
        NinlilDnsMongoContext mongo = scope.ServiceProvider.GetService<NinlilDnsMongoContext>();
        if (mongo is null)
        {
            NinlilDnsContext db = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
            await db
                .Metrics.Where(row => row.NodeId == FirstNode || row.NodeId == SecondNode)
                .ExecuteDeleteAsync();
            await db
                .DnsQueryTopItems.Where(row => row.NodeId == FirstNode || row.NodeId == SecondNode)
                .ExecuteDeleteAsync();
        }
        else
        {
            await mongo.Metrics.DeleteManyAsync(row =>
                row.NodeId == FirstNode || row.NodeId == SecondNode
            );
            await mongo.DnsQueryTopItems.DeleteManyAsync(row =>
                row.NodeId == FirstNode || row.NodeId == SecondNode
            );
        }

        await InsertAsync(
            database,
            mongo?.Metrics,
            GenerateMetrics(end),
            "statistics metrics",
            log
        );
        await InsertAsync(
            database,
            mongo?.DnsQueryTopItems,
            GenerateTopItems(BenchmarkDataSet.ShapeFor(scale), seed.CreatedAtUtc, end, scale),
            "statistics top items",
            log
        );
        SeedWriter writer = new(database.Services, log);
        await writer.AddAllAsync<ZoneEntity, IZoneRepository>(
            "statistics marker",
            [BenchmarkDataSet.NewZone(Marker, end)]
        );
        return end;
    }

    private static IEnumerable<MetricEntity> GenerateMetrics(DateTimeOffset end)
    {
        foreach (Guid node in new[] { FirstNode, SecondNode })
        {
            for (DateTimeOffset hour = end.AddDays(-90); hour < end; hour = hour.AddHours(1))
            {
                bool recent = hour >= end.AddDays(-2);
                foreach (
                    (string name, int value) in new (string, int)[]
                    {
                        ("queries.total", 3_600),
                        ("queries.blocked", 360),
                        ("queries.cached", 1_200),
                        ("queries.nxdomain", 180),
                        ("queries.servfail", 60),
                        ("latency.sum.us", 7_200_000),
                        ("latency.count", 3_600),
                    }
                )
                {
                    yield return Metric(node, "dns", name, 3600, hour, value);
                    if (recent)
                        for (int minute = 0; minute < 60; minute++)
                            yield return Metric(
                                node,
                                "dns",
                                name,
                                60,
                                hour.AddMinutes(minute),
                                value / 60
                            );
                }

                yield return Metric(node, "dns", "qtype.A", 3600, hour, 2_400);
                yield return Metric(node, "dns", "qtype.AAAA", 3600, hour, 1_200);
                yield return Metric(node, "dns", "rcode.NoError", 3600, hour, 3_360);
                yield return Metric(node, "dns", "rcode.NxDomain", 3600, hour, 180);
                yield return Metric(node, "dns", "rcode.ServerFailure", 3600, hour, 60);
                yield return Metric(node, "dns", "source.Cache", 3600, hour, 1_200);
                yield return Metric(node, "dns", "source.Blocked", 3600, hour, 360);
                yield return Metric(node, "dns", "source.Forwarder", 3600, hour, 2_040);

                yield return Metric(node, "dhcp-v4", "received.DISCOVER", 3600, hour, 120);
                yield return Metric(node, "dhcp-v4", "sent.OFFER", 3600, hour, 60);
                yield return Metric(node, "dhcp-v4", "relay.request.forwarded", 3600, hour, 60);
                yield return Metric(node, "dhcp-v4", "leases.active", 3600, hour, 800);
                for (int pool = 1; pool <= 4; pool++)
                    yield return Metric(
                        node,
                        "dhcp-v4",
                        $"leases.active.scope.00000000-0000-0000-0000-{pool:D12}",
                        3600,
                        hour,
                        200
                    );
            }
        }
    }

    /// <summary>Enumerates hourly top rows with the comparison day's domains drawn from the query log.</summary>
    public static IEnumerable<DnsQueryTopItemEntity> GenerateTopItems(
        BenchmarkDataSetShape shape,
        DateTimeOffset anchor,
        DateTimeOffset end,
        BenchmarkScaleEnum scale
    )
    {
        int perHour = scale == BenchmarkScaleEnum.Large ? 10_000 : 100;
        DateTimeOffset comparisonStart = end.AddDays(-1);
        var exact = BenchmarkDataSet
            .GenerateQueryLog(shape, new(BenchmarkDataSet.RandomSeed), anchor)
            .Where(row => row.OccurredAtUtc >= comparisonStart && row.OccurredAtUtc < end)
            .Select(
                (row, index) =>
                    (
                        Hour: row.OccurredAtUtc.UtcTicks / TimeSpan.TicksPerHour,
                        Node: index % 2 == 0 ? FirstNode : SecondNode,
                        Key: row.QueriedName
                    )
            )
            .GroupBy(row => row.Hour)
            .ToDictionary(
                group => group.Key,
                group => group.GroupBy(row => (row.Node, row.Key)).ToArray()
            );

        for (int index = 0; index < 90 * 24; index++)
        {
            DateTimeOffset hour = end.AddHours(index - 90 * 24);
            int rows = 0;
            if (exact.TryGetValue(hour.UtcTicks / TimeSpan.TicksPerHour, out var items))
                foreach (var item in items)
                {
                    yield return Top(
                        item.Key.Node,
                        hour,
                        DnsQueryTopKindEnum.Domain,
                        item.Key.Key,
                        item.LongCount()
                    );
                    rows++;
                }

            // Keep the comparison day's domain counts exact. Other dimensions fill the remainder
            // so scanning the hour and kind indexes still faces the same total row count.
            DnsQueryTopKindEnum kind =
                hour >= comparisonStart
                    ? DnsQueryTopKindEnum.BlockedDomain
                    : DnsQueryTopKindEnum.Domain;
            for (int rank = rows; rank < perHour; rank++)
            {
                string key = $"statistics-{(rank + index * 31) % (perHour * 5):D6}.bench.";
                yield return Top(
                    rank % 2 == 0 ? FirstNode : SecondNode,
                    hour,
                    kind,
                    key,
                    perHour / (rank + 1)
                );
            }
        }
    }

    private static MetricEntity Metric(
        Guid node,
        string category,
        string name,
        int width,
        DateTimeOffset time,
        int value
    ) =>
        new()
        {
            Id = Guid.CreateVersion7(time),
            CreatedAtUtc = time,
            NodeId = node,
            Category = category,
            Name = name,
            BucketSeconds = width,
            TimestampUtc = time,
            Value = value,
        };

    private static DnsQueryTopItemEntity Top(
        Guid node,
        DateTimeOffset time,
        DnsQueryTopKindEnum kind,
        string key,
        long count
    ) =>
        new()
        {
            Id = Guid.CreateVersion7(time),
            CreatedAtUtc = time,
            NodeId = node,
            BucketStartUtc = time,
            Kind = kind,
            Key = key,
            Count = count,
        };

    private static async Task InsertAsync<TEntity>(
        EngineDatabase database,
        IMongoCollection<TEntity> mongo,
        IEnumerable<TEntity> rows,
        string label,
        TextWriter log
    )
        where TEntity : EntityBase
    {
        int written = 0;
        foreach (TEntity[] chunk in rows.Chunk(SeedWriter.ChunkSize))
        {
            if (mongo is not null)
                await mongo.InsertManyAsync(chunk, new InsertManyOptions { IsOrdered = false });
            else
            {
                await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
                NinlilDnsContext db = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
                db.Set<TEntity>().AddRange(chunk);
                await db.SaveChangesAsync();
            }

            written += chunk.Length;
            if (written % 500_000 == 0)
                await log.WriteLineAsync($"  {label}: {written:N0} written");
        }
        await log.WriteLineAsync($"  {label}: {written:N0} done");
    }
}
