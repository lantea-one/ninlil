using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.ClientIdentity.Presence;

/// <summary>
///     Removes stale discoveries from the primary registry. Each sweep reads the current
///     retention window and uses the newest sighting across all of a device's identities.
/// </summary>
public sealed class DiscoveredClientRetentionService(
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<ClientPresenceOptions> options,
    ILogger<DiscoveredClientRetentionService> logger,
    TimeProvider clock = null
) : BackgroundService
{
    private const int PageSize = 128;
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using PeriodicTimer timer = new(TimeSpan.FromHours(1), time);
        do
        {
            try
            {
                int deleted = await SweepAsync(stoppingToken);
                if (deleted > 0)
                    logger.LogInformation("Removed {Count} stale discovered devices.", deleted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "Could not prune discovered devices. The next sweep will retry."
                );
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Runs one sweep and returns the number of devices removed, excluding concurrent acknowledgements.</summary>
    public async Task<int> SweepAsync(CancellationToken stoppingToken = default)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IDnsClientRepository clients =
            scope.ServiceProvider.GetRequiredService<IDnsClientRepository>();
        IDiscoveredClientPruner pruner =
            scope.ServiceProvider.GetRequiredService<IDiscoveredClientPruner>();
        IEntityChangeNotifier notifier =
            scope.ServiceProvider.GetRequiredService<IEntityChangeNotifier>();
        // Zero retention stops new deletions. An interrupted removal still needs to
        // release its identifiers so the device can be registered again.
        if (await pruner.RecoverAsync(stoppingToken))
            NotifyRegistry(notifier);

        TimeSpan retention = options.CurrentValue.DiscoveredDeviceRetention;
        DateTimeOffset now = time.GetUtcNow();
        if (retention <= TimeSpan.Zero || retention >= now - DateTimeOffset.MinValue)
            return 0;

        DateTimeOffset cutoff = now - retention;
        // NotSeenSinceUtc alone includes devices with no sightings. Only age a device
        // when its addresses supply at least one timestamp.
        DnsClientSearchCriteria criteria = new(
            SeenSinceUtc: DateTimeOffset.MinValue,
            NotSeenSinceUtc: cutoff,
            Origin: DnsClientOriginEnum.Discovered,
            IsAcknowledged: false
        );
        int removed = 0;
        while (true)
        {
            // Each successful removal shrinks the result set. Advancing skip would miss rows.
            IReadOnlyList<DnsClientEntity> page = await clients.SearchAsync(
                criteria,
                0,
                PageSize,
                stoppingToken
            );
            int previous = removed;
            try
            {
                foreach (DnsClientEntity client in page)
                    if (await pruner.TryDeleteAsync(client.Id, cutoff, stoppingToken))
                        removed++;
            }
            finally
            {
                // Conditional deletes bypass tracked saves. Invalidate committed changes even
                // if another transaction in this page fails or the host stops.
                if (removed > previous)
                    NotifyRegistry(notifier);
            }
            if (page.Count < PageSize || previous == removed)
                return removed;
        }
    }

    private static void NotifyRegistry(IEntityChangeNotifier notifier) =>
        notifier.NotifyChanged([
            typeof(DnsClientEntity),
            typeof(DnsClientAddressEntity),
            typeof(DnsClientScheduleEntity),
            typeof(DnsClientListAssignmentEntity),
            typeof(DnsRewriteEntity),
        ]);
}
