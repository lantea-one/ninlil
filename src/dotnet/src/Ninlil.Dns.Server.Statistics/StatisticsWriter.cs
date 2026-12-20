using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dhcp.Common.Enum;
using Ninlil.Dhcp.Common.Statistics;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Statistics;

/// <summary>
///     Persists detached statistics batches under the host's stable node identity and
///     prunes expired minute, hour and top-item buckets across all nodes.
/// </summary>
public sealed class StatisticsWriter : BackgroundService
{
    private const string ScopeGaugePrefix = "leases.active.scope.";
    private const int MinuteSeconds = 60;
    private const int HourSeconds = 3600;

    private readonly DnsStatisticsAccumulator accumulator;
    private readonly IServiceScopeFactory scopeFactory;
    private readonly Guid nodeId;
    private readonly StatisticsOptions options;
    private readonly TimeProvider clock;
    private readonly ILogger<StatisticsWriter> logger;

    // Flushes can already be waiting when the host disposes this service. Leave the gate for
    // those waiters to exit. It does not create a wait handle.
    private readonly SemaphoreSlim flushGate = new(1);
    private long? lastRetention;
    private int disposed;

    internal StatisticsWriter(
        DnsStatisticsAccumulator accumulator,
        IServiceScopeFactory scopeFactory,
        IStatisticsNodeIdentity identity,
        IOptions<StatisticsOptions> options,
        TimeProvider clock,
        ILogger<StatisticsWriter> logger
    )
    {
        this.accumulator = accumulator;
        this.scopeFactory = scopeFactory;
        nodeId = identity.NodeId;
        this.options = options.Value;
        this.clock = clock;
        this.logger = logger;
    }

    /// <summary>
    ///     Writes the current batch. Concurrent requests wait for the active flush to finish.
    /// </summary>
    public async Task FlushAsync(CancellationToken stoppingToken = default)
    {
        await flushGate.WaitAsync(stoppingToken);
        try
        {
            if (Volatile.Read(ref disposed) != 0)
                return;

            DnsStatisticsBatch batch = await accumulator.DrainAsync();
            if (batch.DiscardedHours != 0)
            {
                logger.LogWarning(
                    "DNS statistics discarded {Count} expired in-memory hours or delayed answers.",
                    batch.DiscardedHours
                );
            }

            if (batch.Metrics.Count != 0)
            {
                await WriteAsync<IMetricRepository>(
                    repository =>
                        repository.AddAsync(
                            batch
                                .Metrics.Select(row => new MetricIncrement(
                                    nodeId,
                                    "dns",
                                    row.Name,
                                    row.BucketSeconds,
                                    row.BucketUtc,
                                    row.Value
                                ))
                                .ToArray(),
                            stoppingToken
                        ),
                    "DNS counters",
                    stoppingToken
                );
            }

            if (batch.TopItems.Count != 0)
            {
                await WriteAsync<IDnsQueryTopItemRepository>(
                    repository =>
                        repository.AddAsync(
                            batch
                                .TopItems.Select(row => new DnsQueryTopIncrement(
                                    nodeId,
                                    row.BucketUtc,
                                    row.Kind,
                                    row.Key,
                                    row.Count
                                ))
                                .ToArray(),
                            stoppingToken
                        ),
                    "DNS top items",
                    stoppingToken
                );
            }

            await WriteInScopeAsync(
                provider => WriteDhcpCountersAsync(provider, clock.GetUtcNow(), stoppingToken),
                "DHCP counters",
                stoppingToken
            );
            await WriteInScopeAsync(
                provider => SampleDhcpLeasesAsync(provider, clock.GetUtcNow(), stoppingToken),
                "DHCP lease gauges",
                stoppingToken
            );

            if (
                lastRetention == null
                || clock.GetElapsedTime(lastRetention.Value) >= TimeSpan.FromHours(1)
            )
                await PruneAsync(stoppingToken);
        }
        finally
        {
            flushGate.Release();
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(options.FlushInterval, clock);
        // The lifetime token stops future ticks. The host bounds its wait in StopAsync, so
        // cancellation here would lose a detached batch during a normal shutdown.
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await FlushAsync(CancellationToken.None);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken stoppingToken)
    {
        // A host can request stop after disposing the services. Dispose already cancels the
        // background loop and a final flush then has no live storage scope.
        if (Volatile.Read(ref disposed) != 0)
            return;

        await base.StopAsync(stoppingToken);
        if (!stoppingToken.IsCancellationRequested)
            await FlushAsync(stoppingToken);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0)
            base.Dispose();
    }

    private Task WriteDhcpCountersAsync(
        IServiceProvider provider,
        DateTimeOffset now,
        CancellationToken stoppingToken
    )
    {
        IDhcpMessageCounters counters = provider.GetService<IDhcpMessageCounters>();
        if (counters is null)
            return Task.CompletedTask;

        DhcpMessageCountSnapshot counts = counters.Drain();
        DateTimeOffset minute = DnsStatisticsAccumulator.Align(now, TimeSpan.TicksPerMinute);
        DateTimeOffset hour = DnsStatisticsAccumulator.Align(now, TimeSpan.TicksPerHour);
        List<MetricIncrement> increments = [];
        AppendMessages<Dhcpv4MessageTypeEnum>("dhcp-v4", "received", counts.V4Received);
        AppendMessages<Dhcpv4MessageTypeEnum>("dhcp-v4", "sent", counts.V4Sent);
        AppendMessages<Dhcpv6MessageTypeEnum>("dhcp-v6", "received", counts.V6Received);
        AppendMessages<Dhcpv6MessageTypeEnum>("dhcp-v6", "sent", counts.V6Sent);
        Append("dhcp-v4", "sent.NONE", counts.V4NoReply);
        Append("dhcp-v6", "sent.NONE", counts.V6NoReply);
        AppendRelay("dhcp-v4", counts.V4Relay);
        AppendRelay("dhcp-v6", counts.V6Relay);

        return increments.Count == 0
            ? Task.CompletedTask
            : provider.GetRequiredService<IMetricRepository>().AddAsync(increments, stoppingToken);

        void AppendMessages<T>(string category, string direction, IReadOnlyList<long> values)
            where T : struct, Enum
        {
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i] == 0)
                    continue;

                T type = (T)Enum.ToObject(typeof(T), (byte)i);
                Append(category, $"{direction}.{type.ToString().ToUpperInvariant()}", values[i]);
            }
        }

        void AppendRelay(string category, IReadOnlyList<long> values)
        {
            Append(
                category,
                "relay.request.forwarded",
                values[(int)DhcpRelayCountEnum.RequestForwarded]
            );
            Append(
                category,
                "relay.reply.forwarded",
                values[(int)DhcpRelayCountEnum.ReplyForwarded]
            );
            Append(category, "relay.dropped", values[(int)DhcpRelayCountEnum.Dropped]);
        }

        void Append(string category, string name, long value)
        {
            if (value == 0)
                return;

            increments.Add(new(nodeId, category, name, MinuteSeconds, minute, value));
            increments.Add(new(nodeId, category, name, HourSeconds, hour, value));
        }
    }

    private async Task SampleDhcpLeasesAsync(
        IServiceProvider provider,
        DateTimeOffset now,
        CancellationToken stoppingToken
    )
    {
        DhcpProtocolModeResolver mode = provider.GetService<DhcpProtocolModeResolver>();
        bool v4 = mode?.V4 == DhcpProtocolModeEnum.Local;
        bool v6 = mode?.V6 == DhcpProtocolModeEnum.Local;
        if (!v4 && !v6)
            return;

        IReadOnlyList<ActiveLeaseCount> counts = await provider
            .GetRequiredService<ILeaseRepository>()
            .CountActiveByScopeAsync(now, stoppingToken);
        IMetricRepository metrics = provider.GetRequiredService<IMetricRepository>();
        DateTimeOffset minute = DnsStatisticsAccumulator.Align(now, TimeSpan.TicksPerMinute);
        DateTimeOffset hour = DnsStatisticsAccumulator.Align(now, TimeSpan.TicksPerHour);
        List<MetricSample> samples = [];
        if (v4)
            await AppendGaugesAsync("dhcp-v4", InternetProtocolVersionEnum.IPv4);
        if (v6)
            await AppendGaugesAsync("dhcp-v6", InternetProtocolVersionEnum.IPv6);
        await metrics.SetAsync(samples, stoppingToken);

        async Task AppendGaugesAsync(string category, InternetProtocolVersionEnum protocol)
        {
            Dictionary<string, long> current = counts
                .Where(row => row.ProtocolVersion == protocol)
                .ToDictionary(row => $"{ScopeGaugePrefix}{row.ScopeId:D}", row => row.Count);
            Append(category, "leases.active", current.Values.Sum());

            // The lease query omits empty scopes. Clear stale values using only this node's
            // current hour so a restart or a partially written batch cannot hide a scope.
            IReadOnlyList<MetricSeriesPoint> previous = await metrics.ListSeriesAsync(
                category,
                ScopeGaugePrefix,
                HourSeconds,
                hour,
                hour.AddHours(1),
                nodeId,
                MetricAggregateEnum.Max,
                stoppingToken
            );
            foreach (MetricSeriesPoint point in previous)
                current.TryAdd(point.Name, 0);

            foreach ((string name, long value) in current)
                Append(category, name, value);
        }

        void Append(string category, string name, long value)
        {
            samples.Add(new(nodeId, category, name, MinuteSeconds, minute, value));
            samples.Add(new(nodeId, category, name, HourSeconds, hour, value));
        }
    }

    private async Task PruneAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset utc = clock.GetUtcNow();
        DateTimeOffset minuteCutoff = Cutoff(utc, options.MinuteRetention, TimeSpan.TicksPerMinute);
        DateTimeOffset hourlyCutoff = Cutoff(utc, options.HourlyRetention, TimeSpan.TicksPerHour);

        await WriteAsync<IMetricRepository>(
            repository => repository.DeleteOlderThanAsync(60, minuteCutoff, stoppingToken),
            "minute retention",
            stoppingToken
        );
        await WriteAsync<IMetricRepository>(
            repository => repository.DeleteOlderThanAsync(3600, hourlyCutoff, stoppingToken),
            "hourly retention",
            stoppingToken
        );
        await WriteAsync<IDnsQueryTopItemRepository>(
            repository => repository.DeleteOlderThanAsync(hourlyCutoff, stoppingToken),
            "top-item retention",
            stoppingToken
        );
        lastRetention = clock.GetTimestamp();
    }

    private static DateTimeOffset Cutoff(
        DateTimeOffset utc,
        TimeSpan retention,
        long ticksPerBucket
    ) =>
        DnsStatisticsAccumulator.Align(
            new DateTimeOffset(Math.Max(0, utc.UtcTicks - retention.Ticks), TimeSpan.Zero),
            ticksPerBucket
        );

    private Task WriteAsync<TRepository>(
        Func<TRepository, Task> write,
        string operation,
        CancellationToken stoppingToken
    )
        where TRepository : notnull =>
        WriteInScopeAsync(
            provider => write(provider.GetRequiredService<TRepository>()),
            operation,
            stoppingToken
        );

    private async Task WriteInScopeAsync(
        Func<IServiceProvider, Task> write,
        string operation,
        CancellationToken stoppingToken
    )
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            await write(scope.ServiceProvider);
        }
        catch (Exception error)
            when (error is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            // A repository can commit part of a batch before a failure. Repeating the increments
            // without knowing what committed could double-count answers.
            logger.LogError(error, "Statistics write failed for {Operation}.", operation);
        }
    }
}
