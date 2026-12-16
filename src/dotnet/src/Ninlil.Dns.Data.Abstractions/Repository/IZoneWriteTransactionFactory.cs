// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>
///     Opens a protected DNS write scope before the zone's records and ownership are read.
///     Use the zone, record and ownership lookups and the unit of work in the same scope.
/// </summary>
public interface IZoneWriteTransactionFactory
{
    /// <summary>
    ///     Starts the transaction for the zone. Competing writes can wait or fail with a storage
    ///     conflict. Use a fresh primary scope, stage the writes, save them and then commit.
    /// </summary>
    /// <returns>The transaction, or null when the deployment lacks transactional writes.</returns>
    Task<IUnitOfWorkTransaction> BeginAsync(Guid zoneId, CancellationToken stoppingToken = default);

    /// <summary>
    ///     Starts a transaction for new zones before checking name availability. Relational
    ///     providers enforce unique zone names. A provider without that index must serialize
    ///     competing creations even though the proposed zone does not yet exist.
    /// </summary>
    Task<IUnitOfWorkTransaction> BeginCreationAsync(
        Guid zoneId,
        CancellationToken stoppingToken = default
    ) => BeginAsync(zoneId, stoppingToken);
}
