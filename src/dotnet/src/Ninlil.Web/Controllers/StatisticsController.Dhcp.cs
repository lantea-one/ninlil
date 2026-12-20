using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dhcp.Server.Core.Statistics;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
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

public partial class StatisticsController
{
    private const string LeasePrefix = "leases.active";
    private const string LeaseScopePrefix = LeasePrefix + ".scope.";

    /// <summary>Reports the configured DHCP modes and live pool utilization for local protocols.</summary>
    [HttpGet("dhcp/summary")]
    [ReadFromReplica]
    [RequirePermission("dhcpscopes:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DhcpStatisticsSummaryExample))]
    public async Task<ActionResult<DhcpStatisticsSummary>> DhcpSummary(
        [FromServices] DhcpProtocolModeResolver mode,
        [FromServices] IDhcpScopeRepository scopes,
        [FromServices] IDhcpScopeStatisticsService statistics,
        CancellationToken stoppingToken
    )
    {
        bool localV4 = mode.V4 == DhcpProtocolModeEnum.Local;
        bool localV6 = mode.V6 == DhcpProtocolModeEnum.Local;
        if (!localV4 && !localV6)
            return new DhcpStatisticsSummary(ToApiMode(mode.V4), ToApiMode(mode.V6), []);

        IReadOnlyList<DhcpScopeEntity> localScopes = await scopes.ListAsync(
            scope =>
                (localV4 && scope.ProtocolVersion == InternetProtocolVersionEnum.IPv4)
                || (localV6 && scope.ProtocolVersion == InternetProtocolVersionEnum.IPv6),
            stoppingToken
        );
        List<DhcpStatisticsScope> details = [];
        foreach (
            DhcpScopeEntity scope in localScopes
                .OrderBy(scope => scope.Name, StringComparer.Ordinal)
                .ThenBy(scope => scope.Id)
        )
        {
            DhcpScopeStatistics value = await statistics.ComputeAsync(scope, stoppingToken);
            double occupiedPercent = value.TotalSlots.IsZero
                ? 0
                : 100
                    * (
                        (double)(value.TotalSlots - value.AvailableSlots) / (double)value.TotalSlots
                    );
            details.Add(
                new DhcpStatisticsScope(
                    scope.Id,
                    scope.Name,
                    scope.ProtocolVersion,
                    scope.Kind,
                    value.TotalSlots.ToString(CultureInfo.InvariantCulture),
                    value.LeasedCount,
                    value.OfferedCount,
                    value.ReservedCount,
                    value.AvailableSlots.ToString(CultureInfo.InvariantCulture),
                    occupiedPercent
                )
                {
                    LeasedPercent = SlotPercent(value.LeasedSlots),
                    OfferedPercent = SlotPercent(value.OfferedSlots),
                    ReservedPercent = SlotPercent(value.ReservedSlots),
                    OtherOccupiedPercent = SlotPercent(value.OtherOccupiedSlots),
                }
            );

            double SlotPercent(int slots) =>
                value.TotalSlots.IsZero ? 0 : 100 * (slots / (double)value.TotalSlots);
        }

        return new DhcpStatisticsSummary(ToApiMode(mode.V4), ToApiMode(mode.V6), details);
    }

    /// <summary>Returns DHCP message counts, relay outcomes and sampled lease gauges by UTC bucket.</summary>
    [HttpGet("dhcp/timeseries")]
    [ReadFromReplica]
    [RequirePermission("dhcpscopes:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DhcpStatisticsSeriesExample))]
    public async Task<ActionResult<IReadOnlyList<DhcpStatisticsPoint>>> DhcpTimeSeries(
        [FromQuery, BindRequired] InternetProtocolVersionEnum protocol,
        [FromQuery, BindRequired] DateTimeOffset fromUtc,
        [FromQuery, BindRequired] DateTimeOffset toUtc,
        [FromQuery, BindRequired] StatisticsBucket bucket,
        [FromQuery] Guid? nodeId,
        CancellationToken stoppingToken
    )
    {
        string category = protocol switch
        {
            InternetProtocolVersionEnum.IPv4 => "dhcp-v4",
            InternetProtocolVersionEnum.IPv6 => "dhcp-v6",
            _ => throw new ValidationException("Choose IPv4 or IPv6 as the DHCP protocol."),
        };
        (DateTimeOffset start, DateTimeOffset end, int seconds) = ReadWindow(
            fromUtc,
            toUtc,
            bucket
        );
        Task<IReadOnlyList<MetricSeriesPoint>> ReadAsync(
            string prefix,
            MetricAggregateEnum aggregate
        ) =>
            metrics.ListSeriesAsync(
                category,
                prefix,
                seconds,
                start,
                end,
                nodeId,
                aggregate,
                stoppingToken
            );

        // Each node writes one value per key and bucket. Across nodes only traffic adds up.
        // Read it by prefix so a large set of shared lease gauges crosses the wire just once.
        IEnumerable<MetricSeriesPoint> rows;
        if (nodeId.HasValue)
            rows = await ReadAsync(null, MetricAggregateEnum.Sum);
        else
        {
            IReadOnlyList<MetricSeriesPoint> received = await ReadAsync(
                "received.",
                MetricAggregateEnum.Sum
            );
            IReadOnlyList<MetricSeriesPoint> sent = await ReadAsync(
                "sent.",
                MetricAggregateEnum.Sum
            );
            IReadOnlyList<MetricSeriesPoint> relay = await ReadAsync(
                "relay.",
                MetricAggregateEnum.Sum
            );
            IReadOnlyList<MetricSeriesPoint> leases = await ReadAsync(
                LeasePrefix,
                MetricAggregateEnum.Max
            );
            rows = received.Concat(sent).Concat(relay).Concat(leases);
        }

        return Ok(
            rows.GroupBy(row => row.TimestampUtc)
                .OrderBy(group => group.Key)
                .Select(group =>
                {
                    Dictionary<string, long> counts = group.ToDictionary(
                        row => row.Name,
                        row => (long)row.Value
                    );
                    List<DhcpScopeLeasePoint> scopes = [];
                    foreach ((string key, long count) in counts)
                    {
                        if (
                            key.StartsWith(LeaseScopePrefix, StringComparison.Ordinal)
                            && Guid.TryParseExact(
                                key[LeaseScopePrefix.Length..],
                                "D",
                                out Guid scopeId
                            )
                        )
                            scopes.Add(new(scopeId, count));
                    }

                    return new DhcpStatisticsPoint(
                        group.Key,
                        MessageCounts("received."),
                        MessageCounts("sent."),
                        counts.GetValueOrDefault("relay.request.forwarded"),
                        counts.GetValueOrDefault("relay.reply.forwarded"),
                        counts.GetValueOrDefault("relay.dropped"),
                        counts.TryGetValue(LeasePrefix, out long leases) ? leases : null,
                        scopes.OrderBy(scope => scope.ScopeId).ToArray()
                    );

                    StatisticsCount[] MessageCounts(string prefix) =>
                        counts
                            .Where(item => item.Key.StartsWith(prefix, StringComparison.Ordinal))
                            .OrderBy(item => item.Key, StringComparer.Ordinal)
                            .Select(item => new StatisticsCount(
                                item.Key[prefix.Length..],
                                item.Value
                            ))
                            .ToArray();
                })
                .ToArray()
        );
    }

    private static DhcpStatisticsMode ToApiMode(DhcpProtocolModeEnum mode) =>
        mode switch
        {
            DhcpProtocolModeEnum.Local => DhcpStatisticsMode.Local,
            DhcpProtocolModeEnum.Relay => DhcpStatisticsMode.Relay,
            _ => DhcpStatisticsMode.Off,
        };
}
