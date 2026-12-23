using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Cluster.Options;
using Ninlil.Dns.Server.ClusterSync.Shared;
using Ninlil.Dns.Server.Core.ClusterSync;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.ClusterSync.Forwarding;

/// <summary>
///     This class is the sending-side subscriber for <see cref="DnsForwarderChangedEvent" /> (see
///     <see cref="ClusterConfigSyncSubscriberBase{TEntity}" /> for the shared flow).
/// </summary>
public class ForwarderClusterSyncEventSubscriber(
    IServiceScopeFactory scopeFactory,
    IClusterConfigSyncBroadcaster broadcaster,
    IOptionsMonitor<ClusterOptions> clusterOptions,
    ILogger<ForwarderClusterSyncEventSubscriber> logger
)
    : ClusterConfigSyncSubscriberBase<DnsForwarderEntity>(
        scopeFactory,
        broadcaster,
        clusterOptions,
        logger
    ),
        IDnsServerEventSubscriber<DnsForwarderChangedEvent>
{
    /// <inheritdoc />
    protected override string EntityType => ForwarderClusterConfigSyncApplier.EntityTypeName;

    /// <inheritdoc />
    public ValueTask HandleAsync(
        DnsForwarderChangedEvent domainEvent,
        CancellationToken stoppingToken
    )
    {
        // A scoped forwarder stays on this node. Moving a global forwarder into a local
        // scope retires its global copy on peers, including offline peers via a tombstone.
        if (domainEvent.IsScoped && !domainEvent.WasGlobal)
            return ValueTask.CompletedTask;

        _ = BroadcastChangeAsync(
            domainEvent.ForwarderId,
            domainEvent.IsDeleted || domainEvent.IsScoped,
            domainEvent.OccurredAtUtc,
            stoppingToken
        );
        return ValueTask.CompletedTask;
    }
}
