using Ninlil.Common.Valkey;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.AccessControl;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Web.Valkey;

/// <summary>
///     Relays committed changes between hosts sharing a database. A peer notification expires
///     snapshots or reloads caches directly, so it cannot trigger another NOTIFY or webhook.
/// </summary>
public sealed class ValkeyEntityChangeRelay(
    IValkeyConnection connection,
    DnsServerEventPublisher publisher,
    IEntityChangeRelaySource source,
    DnsAccessControlRuleCache accessRules,
    PeerZoneCacheRefresh zones,
    ILogger<ValkeyEntityChangeRelay> logger
)
    : ValkeyChangeRelay(connection, publisher.InstanceId, KnownTypes, logger),
        IDnsServerEventSubscriber<DnsZoneChangedEvent>
{
    // Resolve names only against the two local entity assemblies. Peers on a newer version
    // can send names this instance does not know.
    private static readonly Type[] KnownTypes =
    [
        .. new[] { typeof(EntityBase).Assembly, typeof(DhcpScopeEntity).Assembly }
            .SelectMany(assembly => assembly.GetExportedTypes())
            .Where(type => !type.IsAbstract && typeof(EntityBase).IsAssignableFrom(type)),
    ];

    /// <inheritdoc />
    public ValueTask HandleAsync(DnsZoneChangedEvent domainEvent, CancellationToken stoppingToken)
    {
        PublishZone(domainEvent.ZoneId);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using IDisposable subscription = source.SubscribeLocalChanges(PublishTypes);
        await base.ExecuteAsync(stoppingToken);
    }

    /// <inheritdoc />
    protected override async Task ApplyAsync(
        IReadOnlyCollection<Type> types,
        IReadOnlyCollection<Guid> zoneIds,
        CancellationToken stoppingToken
    )
    {
        source.NotifyChangedFromRemote(types);
        if (types.Contains(typeof(DnsAccessControlRuleEntity)))
            await accessRules.ReloadAsync(stoppingToken);
        foreach (Guid id in zoneIds)
            await zones.ReloadZoneAsync(id, stoppingToken);
    }

    /// <inheritdoc />
    protected override Task RefreshAllAsync(CancellationToken stoppingToken)
    {
        // Pub/sub has no replay. Expire every subscribed snapshot once and read the two
        // eager caches from the primary, including zones deleted while we were offline.
        source.NotifyChangedFromRemote(KnownTypes);
        return Task.WhenAll(
            accessRules.ReloadAsync(stoppingToken),
            zones.ReloadAllAsync(stoppingToken)
        );
    }
}
