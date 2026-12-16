using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>
///     This interface reads and stages DNS name ownership changes for secure dynamic updates.
///     Callers use a primary scope and save the changes with the related record writes through
///     <see cref="IUnitOfWork" />.
/// </summary>
public interface IDnsNameOwnerRepository : IRepository<DnsNameOwnerEntity>
{
    /// <summary>
    ///     Finds the persisted claim at a DNS name within a zone, or returns
    ///     <see langword="null" /> if the name has no owner.
    /// </summary>
    Task<DnsNameOwnerEntity> GetAsync(
        Guid zoneId,
        string name,
        CancellationToken stoppingToken = default
    );

    /// <summary>
    ///     Stages a claim at a DNS name. A claim by the same principal keeps the existing
    ///     identifier and creation time. Principal comparison is ordinal.
    /// </summary>
    /// <exception cref="ConflictException">
    ///     Another principal owns the name, or a concurrent insertion wins the claim. The
    ///     conflict can surface when the unit of work saves.
    /// </exception>
    Task SetAsync(DnsNameOwnerEntity owner, CancellationToken stoppingToken = default);

    /// <summary>
    ///     Stages deletion of the claim at a DNS name within a zone, if present.
    /// </summary>
    Task DeleteAsync(Guid zoneId, string name, CancellationToken stoppingToken = default);

    /// <summary>
    ///     Stages deletion of all claims in a zone.
    /// </summary>
    Task DeleteByZoneIdAsync(Guid zoneId, CancellationToken stoppingToken = default);
}
