using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using Ninlil.Benchmarks.Seeding;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.MongoDb;

// Define our namespace.
namespace Ninlil.Benchmarks.Storage;

/// <summary>Measures dashboard rollup reads and a minute's counter writes through storage.</summary>
[Config(typeof(StorageConfig))]
public class StatisticsBenchmarks : StorageBenchmarkBase
{
    private const int Hour = 3600;
    private const int Minute = 60;
    private static readonly Guid Node = StatisticsBenchmarkData.FirstNode;
    private static readonly Guid WriteNode = new("a73dd592-8124-4a79-99af-f460ba63bb13");
    private static readonly DateTimeOffset WriteTime = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private DateTimeOffset end;
    private MetricIncrement[] flush;

    /// <inheritdoc />
    protected override async Task OnSetupAsync()
    {
        end = await StatisticsBenchmarkData.EnsureSeededAsync(
            Database,
            BenchmarkEnvironment.Scale,
            Console.Out
        );
        string[] keys =
        [
            "queries.total",
            "queries.blocked",
            "queries.cached",
            "queries.nxdomain",
            "queries.servfail",
            "latency.sum.us",
            "latency.count",
            "upstream.Primary resolver.latency.sum.us",
            "upstream.Primary resolver.count",
            "upstream.recursive.latency.sum.us",
            "upstream.recursive.count",
        ];
        flush =
        [
            .. keys.SelectMany(key =>
                new[]
                {
                    new MetricIncrement(WriteNode, "dns", key, Minute, WriteTime, 1),
                    new MetricIncrement(WriteNode, "dns", key, Hour, WriteTime, 1),
                }
            ),
            new(WriteNode, "dns", "qtype.A", Hour, WriteTime, 1),
            new(WriteNode, "dns", "qtype.AAAA", Hour, WriteTime, 1),
            new(WriteNode, "dns", "rcode.NoError", Hour, WriteTime, 1),
            new(WriteNode, "dns", "source.Forwarder", Hour, WriteTime, 1),
        ];
    }

    /// <inheritdoc />
    protected override async Task OnCleanupAsync()
    {
        await InScopeAsync(async provider =>
        {
            NinlilDnsMongoContext mongo = provider.GetService<NinlilDnsMongoContext>();
            return mongo is null
                ? await provider
                    .GetRequiredService<NinlilDnsContext>()
                    .Metrics.Where(row => row.NodeId == WriteNode)
                    .ExecuteDeleteAsync()
                : (
                    await mongo.Metrics.DeleteManyAsync(row => row.NodeId == WriteNode)
                ).DeletedCount;
        });
    }

    /// <summary>Reads 24 hours of DNS summary counters for all nodes.</summary>
    [Benchmark]
    public Task<int> Summary24HoursAllNodes() => SummaryAsync(null);

    /// <summary>Reads 24 hours of DNS summary counters for one node.</summary>
    [Benchmark]
    public Task<int> Summary24HoursOneNode() => SummaryAsync(Node);

    /// <summary>Reads seven days of hourly DNS traffic from all nodes.</summary>
    [Benchmark]
    public Task<int> DnsSeries7DaysAllNodes() => DnsSeriesAsync(null);

    /// <summary>Reads seven days of hourly DNS traffic from one node.</summary>
    [Benchmark]
    public Task<int> DnsSeries7DaysOneNode() => DnsSeriesAsync(Node);

    /// <summary>Reads 30 days of DNS answer mix from all nodes.</summary>
    [Benchmark]
    public Task<int> AnswerMix30DaysAllNodes() => AnswerMixAsync(null);

    /// <summary>Reads 30 days of DNS answer mix from one node.</summary>
    [Benchmark]
    public Task<int> AnswerMix30DaysOneNode() => AnswerMixAsync(Node);

    /// <summary>Reads the 50 top domains over 30 days across all nodes.</summary>
    [Benchmark]
    public Task<IReadOnlyList<DnsQueryTopItem>> Top50Rollups30DaysAllNodes() => TopAsync(30, null);

    /// <summary>Reads the 50 top domains over 30 days for one node.</summary>
    [Benchmark]
    public Task<IReadOnlyList<DnsQueryTopItem>> Top50Rollups30DaysOneNode() => TopAsync(30, Node);

    /// <summary>Reads the top 50 domains from the same day as the query-log comparison.</summary>
    [Benchmark]
    public Task<IReadOnlyList<DnsQueryTopItem>> Top50Rollups24HoursAllNodes() => TopAsync(1, null);

    /// <summary>Reads the comparison day's top 50 domains for one node.</summary>
    [Benchmark]
    public Task<IReadOnlyList<DnsQueryTopItem>> Top50Rollups24HoursOneNode() => TopAsync(1, Node);

    /// <summary>Groups the retained query log by domain over the comparison day.</summary>
    [Benchmark]
    public Task<IReadOnlyList<DnsQueryTopItem>> Top50QueryLog24HoursAllNodes() =>
        InScopeAsync<IReadOnlyList<DnsQueryTopItem>>(async provider =>
        {
            NinlilDnsMongoContext mongo = provider.GetService<NinlilDnsMongoContext>();
            IQueryable<DnsQueryLogEntryEntity> log = mongo is null
                ? provider.GetRequiredService<NinlilDnsContext>().DnsQueryLogEntries.AsNoTracking()
                : mongo.DnsQueryLogEntries.AsQueryable();
            DateTimeOffset start = end.AddDays(-1);
            IQueryable<DnsQueryTopItem> top = log.Where(row =>
                    row.OccurredAtUtc >= start && row.OccurredAtUtc < end && row.QueriedName != null
                )
                .GroupBy(row => row.QueriedName)
                .Select(group => new { Key = group.Key, Count = group.LongCount() })
                .OrderByDescending(item => item.Count)
                .ThenBy(item => item.Key)
                .Take(50)
                .Select(row => new DnsQueryTopItem(row.Key, row.Count));
            return mongo is null
                ? await EntityFrameworkQueryableExtensions.ToListAsync(top)
                : await MongoQueryable.ToListAsync(top);
        });

    /// <summary>Reads seven days of DHCP traffic and sample gauges across all nodes.</summary>
    [Benchmark]
    public Task<int> DhcpSeries7DaysAllNodes() => DhcpSeriesAsync(null);

    /// <summary>Reads seven days of DHCP traffic and sample gauges for one node.</summary>
    [Benchmark]
    public Task<int> DhcpSeries7DaysOneNode() => DhcpSeriesAsync(Node);

    /// <summary>Applies a batch of minute, hour and answer mix increments for one node.</summary>
    [Benchmark]
    public Task<int> FlushOneMinute() =>
        WithMetricsAsync(async metrics =>
        {
            await metrics.AddAsync(flush);
            return flush.Length;
        });

    private Task<int> SummaryAsync(Guid? node) =>
        WithMetricsAsync(async metrics =>
        {
            DateTimeOffset start = end.AddDays(-1);
            var totals = await metrics.SumByNameAsync("dns", "queries.", Minute, start, end, node);
            var timings = await metrics.SumByNameAsync("dns", "latency.", Minute, start, end, node);
            return totals.Count + timings.Count;
        });

    private Task<int> DnsSeriesAsync(Guid? node) =>
        WithMetricsAsync(async metrics =>
        {
            var series = await metrics.ListSeriesAsync(
                "dns",
                "queries.",
                Hour,
                end.AddDays(-7),
                end,
                node,
                MetricAggregateEnum.Sum
            );
            return series.Count;
        });

    private Task<int> AnswerMixAsync(Guid? node) =>
        WithMetricsAsync(async metrics =>
        {
            DateTimeOffset start = end.AddDays(-30);
            var types = await metrics.SumByNameAsync("dns", "qtype.", Hour, start, end, node);
            var codes = await metrics.SumByNameAsync("dns", "rcode.", Hour, start, end, node);
            var sources = await metrics.SumByNameAsync("dns", "source.", Hour, start, end, node);
            return types.Count + codes.Count + sources.Count;
        });

    private Task<int> DhcpSeriesAsync(Guid? node) =>
        WithMetricsAsync(async metrics =>
        {
            DateTimeOffset start = end.AddDays(-7);
            if (node.HasValue)
            {
                var points = await metrics.ListSeriesAsync(
                    "dhcp-v4",
                    null,
                    Hour,
                    start,
                    end,
                    node,
                    MetricAggregateEnum.Sum
                );
                return points.Count;
            }

            int rows = 0;
            foreach (string prefix in new[] { "received.", "sent.", "relay." })
                rows += (
                    await metrics.ListSeriesAsync(
                        "dhcp-v4",
                        prefix,
                        Hour,
                        start,
                        end,
                        node,
                        MetricAggregateEnum.Sum
                    )
                ).Count;
            var leases = await metrics.ListSeriesAsync(
                "dhcp-v4",
                "leases.active",
                Hour,
                start,
                end,
                node,
                MetricAggregateEnum.Max
            );
            return rows + leases.Count;
        });

    private Task<IReadOnlyList<DnsQueryTopItem>> TopAsync(int days, Guid? node) =>
        InScopeAsync(provider =>
        {
            // MySQL scans 21.6 million rows for a Large 30-day ranking. Measure the
            // full query even when it outlasts the driver's 30-second default.
            if (days == 30 && Engine == StorageEngineEnum.MySql)
                provider.GetRequiredService<NinlilDnsContext>().Database.SetCommandTimeout(600);

            return provider
                .GetRequiredService<IDnsQueryTopItemRepository>()
                .TopAsync(DnsQueryTopKindEnum.Domain, end.AddDays(-days), end, 50, node);
        });

    private Task<int> WithMetricsAsync(Func<IMetricRepository, Task<int>> action) =>
        InScopeAsync(provider => action(provider.GetRequiredService<IMetricRepository>()));
}
