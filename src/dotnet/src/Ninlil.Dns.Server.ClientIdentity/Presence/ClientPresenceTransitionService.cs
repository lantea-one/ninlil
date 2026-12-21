using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.ClientIdentity.Presence;

/// <summary>
///     Detects favourites that go quiet between presence checks. The last sighting stays
///     in storage, so startup can cover one interval without replaying older departures.
/// </summary>
public sealed class ClientPresenceTransitionService(
    IServiceScopeFactory scopeFactory,
    ClientPresenceFlushService flush,
    IOptionsMonitor<ClientPresenceOptions> options,
    ILogger<ClientPresenceTransitionService> logger,
    TimeProvider clock = null
) : BackgroundService
{
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        DateTimeOffset previous = time.GetUtcNow() - options.CurrentValue.FlushInterval;
        while (!stoppingToken.IsCancellationRequested)
        {
            DateTimeOffset now = time.GetUtcNow();
            try
            {
                if (now > previous)
                {
                    await SweepAsync(previous, now, stoppingToken);
                    previous = now;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "Could not check offline devices. The next sweep will retry this interval."
                );
            }

            await Task.Delay(options.CurrentValue.FlushInterval, time, stoppingToken);
        }
    }

    /// <summary>
    ///     Publishes one departure per favourite whose most recent address goes offline
    ///     between the two checks. Returns the number of departures published.
    /// </summary>
    public async Task<int> SweepAsync(
        DateTimeOffset previousTickUtc,
        DateTimeOffset nowUtc,
        CancellationToken stoppingToken = default
    )
    {
        TimeSpan window = options.CurrentValue.OnlineWindow;
        if (
            previousTickUtc >= nowUtc
            || window < TimeSpan.Zero
            || window > previousTickUtc - DateTimeOffset.MinValue
        )
            return 0;

        // A device exactly one window old is still online. Adjacent sweeps therefore
        // include the earlier cutoff and exclude the later one.
        DateTimeOffset from = previousTickUtc - window;
        DateTimeOffset until = nowUtc - window;
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IDnsClientAddressRepository addresses =
            scope.ServiceProvider.GetRequiredService<IDnsClientAddressRepository>();
        IReadOnlyList<DnsClientAddressEntity> candidates = await addresses.ListLastSeenBetweenAsync(
            from,
            until,
            stoppingToken
        );
        if (candidates.Count == 0)
            return 0;

        Guid[] ids = [.. candidates.Select(row => row.ClientId).Distinct()];
        IDnsClientRepository clients =
            scope.ServiceProvider.GetRequiredService<IDnsClientRepository>();
        IReadOnlyList<DnsClientEntity> favorites = await clients.ListAsync(
            client => client.IsFavorite && ids.Contains(client.Id),
            stoppingToken
        );
        if (favorites.Count == 0)
            return 0;

        // The normal flush and this timer may wake in either order. Drain pending
        // sightings before re-reading all identities, including still-active siblings.
        await flush.FlushAsync(stoppingToken);
        Dictionary<Guid, DnsClientEntity> byId = favorites.ToDictionary(client => client.Id);
        IReadOnlyList<DnsClientAddressEntity> rows = await addresses.ListByClientIdsAsync(
            byId.Keys,
            stoppingToken
        );
        IDnsServerEventPublisher publisher =
            scope.ServiceProvider.GetRequiredService<IDnsServerEventPublisher>();
        int count = 0;
        foreach (var group in rows.GroupBy(row => row.ClientId))
        {
            DnsClientAddressEntity latest = group.MaxBy(row => row.LastSeenUtc);
            if (latest.LastSeenUtc is not { } last || last < from || last >= until)
                continue;

            DnsClientEntity client = byId[group.Key];
            publisher.Publish(
                new ClientWentOfflineEvent(
                    nowUtc,
                    client.Id,
                    client.DisplayName,
                    latest.ClientIdentifier,
                    latest.Address
                )
            );
            count++;
        }
        return count;
    }
}
