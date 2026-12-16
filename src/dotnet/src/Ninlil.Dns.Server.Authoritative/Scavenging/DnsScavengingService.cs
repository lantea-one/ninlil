using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.CloudSync;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Dns.Server.Authoritative.Options;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Scavenging;

/// <summary>
///     Schedules aging passes over primary zones and serves the zone controller's on-demand
///     requests. Each batch opens a fresh primary scope and rechecks policy under the zone lock.
/// </summary>
public sealed class DnsScavengingService(
    IServiceScopeFactory scopeFactory,
    IOptions<DnsScavengingOptions> options,
    TimeProvider clock,
    ILogger<DnsScavengingService> logger
) : BackgroundService
{
    private const int BatchSize = 100;

    /// <summary>
    ///     Removes expired records from one zone. Returns null if the zone does not exist
    ///     or zero when the zone has aging disabled.
    /// </summary>
    public async Task<int?> ScavengeZoneAsync(
        Guid zoneId,
        CancellationToken stoppingToken = default
    )
    {
        int total = 0;
        while (true)
        {
            stoppingToken.ThrowIfCancellationRequested();
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            IZoneUpdateService writer =
                scope.ServiceProvider.GetRequiredService<IZoneUpdateService>();
            var batch = await writer.ScavengeBatchAsync(zoneId, BatchSize, stoppingToken);
            if (batch is null)
                return total == 0 ? null : total;
            if (batch.Value.Deleted > 0)
            {
                total += batch.Value.Deleted;
                ZoneEntity zone = await scope
                    .ServiceProvider.GetRequiredService<IZoneRepository>()
                    .GetByIdAsync(zoneId, stoppingToken);
                if (zone?.Type == ZoneTypeEnum.CloudPrimary)
                    scope.ServiceProvider.GetService<ICloudZoneSyncTrigger>()?.RequestSync(zoneId);
            }
            if (!batch.Value.MayHaveMore)
                return total;
        }
    }

    /// <summary>Waits between passes so a slow sweep never overlaps the next scheduled sweep.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enable)
            return;
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(options.Value.Interval, clock, stoppingToken);
            try
            {
                await RunPassAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not enumerate DNS zones for scavenging.");
            }
        }
    }

    internal async Task RunPassAsync(CancellationToken stoppingToken)
    {
        for (int offset = 0; ; offset += BatchSize)
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            IZoneRepository zones = scope.ServiceProvider.GetRequiredService<IZoneRepository>();
            IReadOnlyList<ZoneEntity> page = await zones.SearchAsync(
                offset,
                BatchSize,
                stoppingToken
            );
            foreach (ZoneEntity zone in page)
            {
                stoppingToken.ThrowIfCancellationRequested();
                if (
                    !zone.AgingEnabled
                    || zone.Type is not (ZoneTypeEnum.Primary or ZoneTypeEnum.CloudPrimary)
                )
                    continue;
                try
                {
                    int? count = await ScavengeZoneAsync(zone.Id, stoppingToken);
                    if (count > 0)
                        logger.LogInformation(
                            "Removed {Count} expired dynamic records from zone '{ZoneName}'.",
                            count,
                            zone.Name
                        );
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(
                        exception,
                        "Could not scavenge DNS zone '{ZoneName}'.",
                        zone.Name
                    );
                }
            }
            if (page.Count < BatchSize)
                return;
        }
    }
}
