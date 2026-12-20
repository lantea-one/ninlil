using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Statistics;

/// <summary>
///     Persists detached statistics batches under the host's stable node identity and
///     prunes expired minute, hour and top-item buckets across all nodes.
/// </summary>
public sealed class StatisticsWriter : BackgroundService
{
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

    private async Task WriteAsync<TRepository>(
        Func<TRepository, Task> write,
        string operation,
        CancellationToken stoppingToken
    )
        where TRepository : notnull
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            await write(scope.ServiceProvider.GetRequiredService<TRepository>());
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
