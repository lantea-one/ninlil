// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>
///     Connects the in-process change notifier to a peer relay without echoing remote changes.
/// </summary>
public interface IEntityChangeRelaySource
{
    /// <summary>
    ///     Subscribes to changes made on this instance, including explicit peer notifications.
    ///     The callback runs on the caller's thread and must return without waiting for delivery.
    /// </summary>
    /// <param name="callback">Receives the entity types that changed.</param>
    /// <returns>A handle that removes the subscription when disposed.</returns>
    IDisposable SubscribeLocalChanges(Action<IReadOnlyCollection<Type>> callback);

    /// <summary>
    ///     Expires local caches for a change received from a peer. Only ordinary change
    ///     subscribers receive it, so the relay never publishes it again.
    /// </summary>
    /// <param name="entityTypes">The known CLR types of the changed entities.</param>
    void NotifyChangedFromRemote(IReadOnlyCollection<Type> entityTypes);

    /// <summary>
    ///     Sends a committed local change to relay subscribers only. A writer uses this when
    ///     it suppresses the ordinary notification and already updates its own caches.
    /// </summary>
    /// <param name="entityTypes">The CLR types whose caches peers must expire.</param>
    void NotifyChangedForPeers(IReadOnlyCollection<Type> entityTypes);
}
