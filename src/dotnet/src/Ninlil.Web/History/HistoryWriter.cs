using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Web.History;

/// <summary>
///     Persists the host's recent operational history on the primary. Each batch gets an
///     independent scope so a failed request cannot commit its pending work through this writer.
///     A failed batch is dropped because retrying a partial commit can duplicate events.
/// </summary>
public sealed class HistoryWriter(
    HistoryBuffer buffer,
    IServiceScopeFactory scopes,
    IHostApplicationLifetime lifetime,
    ILogger<HistoryWriter> logger
) : BackgroundService
{
    private const int BatchSize = 128;
    private const int PruneSize = 1000;
    private DateTimeOffset nextPrune;

    /// <summary>Records lifecycle changes and services both queues at the same rate.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var started = lifetime.ApplicationStarted.Register(() =>
            buffer.Server(ServerEvent.HostStarted)
        );
        using var stopping = lifetime.ApplicationStopping.Register(() =>
            buffer.Server(ServerEvent.HostStopping)
        );
        try
        {
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await FlushAsync(stoppingToken);
                if (DateTimeOffset.UtcNow >= nextPrune)
                    await PruneAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host cancels this loop before awaiting the final bounded drain.
        }
        using CancellationTokenSource drain = new(TimeSpan.FromSeconds(4));
        for (int batch = 0; batch < 8 && !drain.IsCancellationRequested; batch++)
            if (!await FlushAsync(drain.Token))
                break;
    }

    private async Task<bool> FlushAsync(CancellationToken stoppingToken)
    {
        long dropped = buffer.TakeDroppedCount();
        if (dropped > 0)
            logger.LogWarning("History queues dropped {Count} entries while full.", dropped);
        List<LogEntity> entries = [];
        for (int i = 0; i < BatchSize && buffer.TryReadAudit(out LogEntity audit); i++)
            entries.Add(audit);
        for (int i = 0; i < BatchSize && buffer.TryReadServer(out LogEntity server); i++)
            entries.Add(server);
        if (entries.Count == 0)
            return false;
        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            ILogRepository logs = scope.ServiceProvider.GetRequiredService<ILogRepository>();
            await logs.AddRangeAsync(entries, stoppingToken);
            await scope
                .ServiceProvider.GetRequiredService<IUnitOfWork>()
                .SaveChangesAsync(stoppingToken);
            return true;
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Could not save {Count} history entries ({FailureType}).",
                entries.Count,
                exception.GetType().Name
            );
            return false;
        }
    }

    private async Task PruneAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        nextPrune = now.AddMinutes(5);
        try
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            ILogRepository logs = scope.ServiceProvider.GetRequiredService<ILogRepository>();
            int audit = await logs.DeleteOlderThanAsync(
                now.AddDays(-30),
                HistoryBuffer.AuditCategory,
                PruneSize,
                stoppingToken
            );
            int server = await logs.DeleteOlderThanAsync(
                now.AddDays(-30),
                HistoryBuffer.ServerCategory,
                PruneSize,
                stoppingToken
            );
            // Catch up one batch at a time after downtime without starving pending writes.
            nextPrune = audit == PruneSize || server == PruneSize ? now : now.AddHours(1);
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                "Could not expire history entries ({FailureType}).",
                exception.GetType().Name
            );
        }
    }
}
