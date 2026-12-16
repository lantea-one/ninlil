using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Dnssec;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Cache;

/// <summary>
///     Refreshes the local zone data that may have changed on another instance sharing the primary
///     database. The Valkey relay invokes these methods when it receives an update or reconnects.
/// </summary>
public sealed class PeerZoneCacheRefresh(
    AuthoritativeZoneCache zoneCache,
    SignedZoneCache signedZoneCache,
    IServiceScopeFactory scopeFactory
)
{
    /// <summary>Refreshes the records and signing state for a change reported by a peer.</summary>
    public async Task ReloadZoneAsync(Guid zoneId, CancellationToken stoppingToken)
    {
        await zoneCache.ReloadZoneAsync(zoneId, stoppingToken);
        await signedZoneCache.ReloadPeerZoneAsync(zoneId, fullRefresh: false, stoppingToken);
    }

    /// <summary>Reconciles zones after a gap in notifications, including deletions and key changes.</summary>
    public async Task ReloadAllAsync(CancellationToken stoppingToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IReadOnlyList<ZoneEntity> enabled = await scope
            .ServiceProvider.GetRequiredService<IZoneRepository>()
            .ListAsync(zone => !zone.IsDisabled, stoppingToken);
        HashSet<Guid> ids =
        [
            .. enabled
                .Where(zone => AuthoritativeZoneCache.IsAnswerableZoneType(zone.Type))
                .Select(zone => zone.Id),
            .. zoneCache.GetCachedZones().Select(zone => zone.Zone.Id),
            .. signedZoneCache.TrackedZoneIds,
        ];

        // Reload even when the records match. A missed key change affects the child's DNSKEY
        // and the parent's DS without changing a stored record in the child.
        List<Exception> failures = [];
        foreach (Guid zoneId in ids)
        {
            try
            {
                await zoneCache.ReloadZoneAsync(zoneId, stoppingToken);
                await signedZoneCache.ReloadPeerZoneAsync(zoneId, fullRefresh: true, stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A malformed zone must not prevent its peers from catching up after an outage.
                failures.Add(exception);
            }
        }

        if (failures.Count != 0)
            throw new AggregateException("One or more zones could not be refreshed.", failures);
    }
}
