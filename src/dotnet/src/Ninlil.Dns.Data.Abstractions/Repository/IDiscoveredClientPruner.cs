// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>Rechecks retention against live registry data before removing a discovery and its dependents.</summary>
public interface IDiscoveredClientPruner
{
    /// <summary>
    ///     Finishes interrupted cleanup on engines without multi-document transactions.
    ///     Returns true when registry caches need to reload.
    /// </summary>
    Task<bool> RecoverAsync(CancellationToken stoppingToken = default) => Task.FromResult(false);

    /// <summary>
    ///     Removes the client only if it is still an unacknowledged discovery with a known
    ///     last sighting strictly before the cutoff. Returns true after the deletion commits.
    /// </summary>
    Task<bool> TryDeleteAsync(
        Guid id,
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    );
}
