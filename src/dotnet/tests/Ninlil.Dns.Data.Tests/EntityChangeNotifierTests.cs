using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.Tests;

/// <summary>
///     Exercises the real in-process change notifier with local cache and peer subscriptions.
/// </summary>
public sealed class EntityChangeNotifierTests
{
    /// <summary>
    ///     Remote changes expire matching caches without causing a second relay publication.
    /// </summary>
    [Fact]
    public void NotifyChangedFromRemote_ExpiresMatchingCachesWithoutAnEcho()
    {
        EntityChangeNotifier notifier = new();
        IEntityChangeRelaySource relay = notifier;
        List<Type> cacheTypes = [];
        List<Type> outboundTypes = [];
        using IDisposable cache = notifier.Subscribe(
            [typeof(DnsRewriteEntity)],
            cacheTypes.AddRange
        );
        using IDisposable outbound = relay.SubscribeLocalChanges(outboundTypes.AddRange);

        relay.NotifyChangedFromRemote([typeof(DnsRewriteEntity), typeof(DnsFilterListEntryEntity)]);

        Assert.Equal([typeof(DnsRewriteEntity)], cacheTypes);
        Assert.Empty(outboundTypes);
    }

    /// <summary>
    ///     An explicit peer notification can carry a suppressed type without expiring local caches.
    /// </summary>
    [Fact]
    public void NotifyChangedForPeers_DeliversTheSuppressedTypeToTheRelayOnly()
    {
        EntityChangeNotifier notifier = new();
        IEntityChangeRelaySource relay = notifier;
        List<Type> cacheTypes = [];
        List<Type> outboundTypes = [];
        using IDisposable cache = notifier.Subscribe([], cacheTypes.AddRange);
        using IDisposable outbound = relay.SubscribeLocalChanges(outboundTypes.AddRange);

        using IDisposable suppression = EntityChangeSuppression.Begin(
            typeof(DnsFilterListEntryEntity)
        );
        relay.NotifyChangedForPeers([typeof(DnsFilterListEntryEntity)]);

        Assert.Empty(cacheTypes);
        Assert.Equal([typeof(DnsFilterListEntryEntity)], outboundTypes);
    }

    /// <summary>
    ///     Local changes reach both subscriptions. Disposing the relay subscription
    ///     removes only the outbound notification.
    /// </summary>
    [Fact]
    public void NotifyChanged_WithSuppressionAndDisposal_KeepsLocalCacheNotifications()
    {
        EntityChangeNotifier notifier = new();
        IEntityChangeRelaySource relay = notifier;
        List<Type> cacheTypes = [];
        List<Type> outboundTypes = [];
        using IDisposable cache = notifier.Subscribe([], cacheTypes.AddRange);

        using (relay.SubscribeLocalChanges(outboundTypes.AddRange))
        using (EntityChangeSuppression.Begin(typeof(DnsFilterListEntryEntity)))
        {
            notifier.NotifyChanged([typeof(DnsRewriteEntity), typeof(DnsFilterListEntryEntity)]);
        }

        notifier.NotifyChanged([typeof(DnsFilterListEntryEntity)]);

        Assert.Equal([typeof(DnsRewriteEntity), typeof(DnsFilterListEntryEntity)], cacheTypes);
        Assert.Equal([typeof(DnsRewriteEntity)], outboundTypes);
    }
}
