using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Statistics;
using Ninlil.Web.Examples.Statistics;
using Ninlil.Web.Models;
using Ninlil.Web.Routing;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>Reads persisted DNS and DHCP statistics for one node or the shared store.</summary>
[ApiController]
[Route("api/statistics")]
public partial class StatisticsController(
    IMetricRepository metrics,
    IDnsQueryTopItemRepository topItems,
    IClusterNodeRepository peers,
    IStatisticsNodeIdentity identity,
    IOptions<StatisticsOptions> options,
    TimeProvider clock = null
) : ControllerBase
{
    private const string DnsCategory = "dns";
    private const string UpstreamPrefix = "upstream.";
    private const string LatencySuffix = ".latency.sum.us";
    private const string CountSuffix = ".count";

    /// <summary>Lists the nodes with rollups in the selected UTC range.</summary>
    [HttpGet("nodes")]
    [ReadFromReplica]
    [RequirePermission("querylog:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(StatisticsNodesExample))]
    public async Task<ActionResult<IReadOnlyList<StatisticsNode>>> Nodes(
        [FromQuery, BindRequired] DateTimeOffset fromUtc,
        [FromQuery, BindRequired] DateTimeOffset toUtc,
        [FromQuery] Guid? nodeId,
        CancellationToken stoppingToken
    )
    {
        StatisticsBucket bucket = DefaultBucket(fromUtc, toUtc);
        (DateTimeOffset start, DateTimeOffset end, _) = ReadWindow(fromUtc, toUtc, bucket);
        Guid[] nodes = (await metrics.ListNodeIdsAsync(start, end, stoppingToken))
            .Where(id => nodeId is null || id == nodeId)
            .ToArray();

        Dictionary<Guid, string> names = [];
        // Bound each IN predicate for providers that limit the number of query parameters.
        foreach (Guid[] batch in nodes.Where(id => id != identity.NodeId).Chunk(500))
        {
            IReadOnlyList<ClusterNodeEntity> matching = await peers.ListAsync(
                peer => batch.Contains(peer.RemoteNodeId),
                stoppingToken
            );
            foreach (ClusterNodeEntity peer in matching)
                names.TryAdd(peer.RemoteNodeId, peer.Name);
        }

        return Ok(
            nodes
                .Select(id => new StatisticsNode(
                    id,
                    id == identity.NodeId
                        ? "this node"
                        : names.GetValueOrDefault(id) ?? id.ToString(),
                    id == identity.NodeId
                ))
                .OrderByDescending(node => node.IsThisNode)
                .ThenBy(node => node.Name, StringComparer.Ordinal)
                .ThenBy(node => node.NodeId)
                .ToArray()
        );
    }

    /// <summary>Returns query totals and the mean response time weighted by measured query count.</summary>
    [HttpGet("summary")]
    [ReadFromReplica]
    [RequirePermission("querylog:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DnsStatisticsSummaryExample))]
    public async Task<ActionResult<DnsStatisticsSummary>> Summary(
        [FromQuery, BindRequired] DateTimeOffset fromUtc,
        [FromQuery, BindRequired] DateTimeOffset toUtc,
        [FromQuery] Guid? nodeId,
        CancellationToken stoppingToken
    )
    {
        (DateTimeOffset start, DateTimeOffset end, int seconds) = ReadWindow(
            fromUtc,
            toUtc,
            DefaultBucket(fromUtc, toUtc)
        );
        Dictionary<string, double> totals = (
            await metrics.SumByNameAsync(
                DnsCategory,
                "queries.",
                seconds,
                start,
                end,
                nodeId,
                stoppingToken
            )
        ).ToDictionary(row => row.Name, row => row.Value);
        Dictionary<string, double> latency = (
            await metrics.SumByNameAsync(
                DnsCategory,
                "latency.",
                seconds,
                start,
                end,
                nodeId,
                stoppingToken
            )
        ).ToDictionary(row => row.Name, row => row.Value);
        return new DnsStatisticsSummary(
            (long)totals.GetValueOrDefault("queries.total"),
            (long)totals.GetValueOrDefault("queries.blocked"),
            (long)totals.GetValueOrDefault("queries.cached"),
            (long)totals.GetValueOrDefault("queries.nxdomain"),
            (long)totals.GetValueOrDefault("queries.servfail"),
            Average(
                latency.GetValueOrDefault("latency.sum.us"),
                (long)latency.GetValueOrDefault("latency.count")
            )
        );
    }

    /// <summary>Reports query totals, block totals and cache hits for populated UTC buckets.</summary>
    [HttpGet("timeseries")]
    [ReadFromReplica]
    [RequirePermission("querylog:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DnsStatisticsSeriesExample))]
    public async Task<ActionResult<IReadOnlyList<DnsStatisticsPoint>>> TimeSeries(
        [FromQuery, BindRequired] DateTimeOffset fromUtc,
        [FromQuery, BindRequired] DateTimeOffset toUtc,
        [FromQuery, BindRequired] StatisticsBucket bucket,
        [FromQuery] Guid? nodeId,
        CancellationToken stoppingToken
    )
    {
        (DateTimeOffset start, DateTimeOffset end, int seconds) = ReadWindow(
            fromUtc,
            toUtc,
            bucket
        );
        IReadOnlyList<MetricSeriesPoint> rows = await metrics.ListSeriesAsync(
            DnsCategory,
            "queries.",
            seconds,
            start,
            end,
            nodeId,
            MetricAggregateEnum.Sum,
            stoppingToken
        );
        return Ok(
            rows.GroupBy(row => row.TimestampUtc)
                .OrderBy(group => group.Key)
                .Select(group =>
                {
                    Dictionary<string, double> counts = group.ToDictionary(
                        row => row.Name,
                        row => row.Value
                    );
                    return new DnsStatisticsPoint(
                        group.Key,
                        (long)counts.GetValueOrDefault("queries.total"),
                        (long)counts.GetValueOrDefault("queries.blocked"),
                        (long)counts.GetValueOrDefault("queries.cached")
                    );
                })
                .ToArray()
        );
    }

    /// <summary>Returns the most frequent recorded domain or client keys by count.</summary>
    [HttpGet("top")]
    [ReadFromReplica]
    [RequirePermission("querylog:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DnsStatisticsTopExample))]
    public async Task<ActionResult<IReadOnlyList<StatisticsCount>>> Top(
        [FromQuery, BindRequired] DnsStatisticsTopKind kind,
        [FromQuery, BindRequired] DateTimeOffset fromUtc,
        [FromQuery, BindRequired] DateTimeOffset toUtc,
        [FromQuery] Guid? nodeId,
        [FromQuery] int? take,
        CancellationToken stoppingToken
    )
    {
        if (!Enum.IsDefined(kind))
            throw new ValidationException("Choose a supported top-list kind.");
        if (take <= 0)
            throw new ValidationException("Take must be positive.");
        (DateTimeOffset start, DateTimeOffset end, _) = ReadWindow(
            fromUtc,
            toUtc,
            StatisticsBucket.Hour
        );
        IReadOnlyList<DnsQueryTopItem> rows = await topItems.TopAsync(
            Enum.Parse<DnsQueryTopKindEnum>(kind.ToString()),
            start,
            end,
            Math.Min(take ?? 10, 100),
            nodeId,
            stoppingToken
        );
        return Ok(rows.Select(row => new StatisticsCount(row.Key, row.Count)).ToArray());
    }

    /// <summary>Returns hourly totals by record type, response code and answer source.</summary>
    [HttpGet("mix")]
    [ReadFromReplica]
    [RequirePermission("querylog:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DnsStatisticsMixExample))]
    public async Task<ActionResult<DnsStatisticsMix>> Mix(
        [FromQuery, BindRequired] DateTimeOffset fromUtc,
        [FromQuery, BindRequired] DateTimeOffset toUtc,
        [FromQuery] Guid? nodeId,
        CancellationToken stoppingToken
    )
    {
        (DateTimeOffset start, DateTimeOffset end, int seconds) = ReadWindow(
            fromUtc,
            toUtc,
            StatisticsBucket.Hour
        );
        // Query only the mix families so a long window doesn't scan unrelated per-upstream dimensions.
        return new DnsStatisticsMix(
            await ReadAsync("qtype."),
            await ReadAsync("rcode."),
            await ReadAsync("source.")
        );

        async Task<StatisticsCount[]> ReadAsync(string prefix) =>
            (
                await metrics.SumByNameAsync(
                    DnsCategory,
                    prefix,
                    seconds,
                    start,
                    end,
                    nodeId,
                    stoppingToken
                )
            )
                .Select(row => new StatisticsCount(row.Name[prefix.Length..], (long)row.Value))
                .OrderByDescending(row => row.Count)
                .ThenBy(row => row.Key, StringComparer.Ordinal)
                .ToArray();
    }

    /// <summary>Returns weighted response latencies per upstream, both overall and by UTC bucket.</summary>
    [HttpGet("upstreams")]
    [ReadFromReplica]
    [RequirePermission("querylog:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DnsStatisticsUpstreamsExample))]
    public async Task<ActionResult<IReadOnlyList<DnsUpstreamStatistics>>> Upstreams(
        [FromQuery, BindRequired] DateTimeOffset fromUtc,
        [FromQuery, BindRequired] DateTimeOffset toUtc,
        [FromQuery, BindRequired] StatisticsBucket bucket,
        [FromQuery] Guid? nodeId,
        CancellationToken stoppingToken
    )
    {
        (DateTimeOffset start, DateTimeOffset end, int seconds) = ReadWindow(
            fromUtc,
            toUtc,
            bucket
        );
        IReadOnlyList<MetricSeriesPoint> rows = await metrics.ListSeriesAsync(
            DnsCategory,
            UpstreamPrefix,
            seconds,
            start,
            end,
            nodeId,
            MetricAggregateEnum.Sum,
            stoppingToken
        );
        var upstreams = rows.Select(row =>
                (
                    Row: row,
                    IsCount: row.Name.EndsWith(CountSuffix, StringComparison.Ordinal),
                    IsSum: row.Name.EndsWith(LatencySuffix, StringComparison.Ordinal)
                )
            )
            .Where(item => item.IsCount || item.IsSum)
            .GroupBy(item =>
                item.Row.Name[
                    UpstreamPrefix.Length..^(
                        item.IsCount ? CountSuffix.Length : LatencySuffix.Length
                    )
                ]
            )
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        return Ok(
            upstreams
                .Select(upstream =>
                {
                    var buckets = upstream
                        .GroupBy(item => item.Row.TimestampUtc)
                        .Select(group =>
                            (
                                group.Key,
                                Count: (long)
                                    group.Where(item => item.IsCount).Sum(item => item.Row.Value),
                                Sum: group.Where(item => item.IsSum).Sum(item => item.Row.Value)
                            )
                        )
                        .Where(point => point.Count > 0)
                        .OrderBy(point => point.Key)
                        .ToArray();
                    long count = buckets.Sum(point => point.Count);
                    return new DnsUpstreamStatistics(
                        upstream.Key,
                        Average(buckets.Sum(point => point.Sum), count),
                        count,
                        buckets
                            .Select(point => new DnsUpstreamPoint(
                                point.Key,
                                point.Sum / point.Count,
                                point.Count
                            ))
                            .ToArray()
                    );
                })
                .Where(upstream => upstream.Count > 0)
                .ToArray()
        );
    }

    private StatisticsBucket DefaultBucket(DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
        toUtc - fromUtc <= TimeSpan.FromHours(48)
        && (clock ?? TimeProvider.System).GetUtcNow() - fromUtc <= options.Value.MinuteRetention
            ? StatisticsBucket.Minute
            : StatisticsBucket.Hour;

    private static (DateTimeOffset Start, DateTimeOffset End, int Seconds) ReadWindow(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        StatisticsBucket bucket
    )
    {
        if (fromUtc > toUtc)
            throw new ValidationException("The start of the range must precede its end.");
        if (!Enum.IsDefined(bucket))
            throw new ValidationException("Choose Minute or Hour as the statistics bucket.");
        if (bucket == StatisticsBucket.Minute && toUtc - fromUtc > TimeSpan.FromHours(48))
            throw new ValidationException("Minute statistics cover at most 48 hours per request.");

        int seconds = bucket == StatisticsBucket.Minute ? 60 : 3600;
        long ticks = TimeSpan.TicksPerSecond * seconds;
        long start = fromUtc.UtcTicks - fromUtc.UtcTicks % ticks;
        long end = toUtc.UtcTicks;
        long remainder = end % ticks;
        if (fromUtc != toUtc && remainder > 0)
        {
            end += ticks - remainder;
            if (end > DateTimeOffset.MaxValue.UtcTicks)
                throw new ValidationException(
                    "The end of the range exceeds the supported bucket boundary."
                );
        }
        return (
            new(start, TimeSpan.Zero),
            new(fromUtc == toUtc ? start : end, TimeSpan.Zero),
            seconds
        );
    }

    private static double? Average(double sum, long count) => count > 0 ? sum / count : null;
}
