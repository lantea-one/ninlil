using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Repository;

/// <summary>
///     This class stages secure-update name claims and deletions on the scoped relational
///     context so the unit of work saves them together with record changes.
/// </summary>
/// <param name="context">The database context to operate against.</param>
public class DnsNameOwnerRepository(NinlilDnsContext context)
    : EntityFrameworkRepositoryBase<DnsNameOwnerEntity>(context),
        IDnsNameOwnerRepository
{
    /// <inheritdoc />
    public Task<DnsNameOwnerEntity> GetAsync(
        Guid zoneId,
        string name,
        CancellationToken stoppingToken = default
    )
    {
        string normalized = DnsNameOwnerEntity.NormalizeName(name);
        return Set.AsNoTracking()
            .SingleOrDefaultAsync(
                owner => owner.ZoneId == zoneId && owner.Name == normalized,
                stoppingToken
            );
    }

    /// <inheritdoc />
    public async Task SetAsync(DnsNameOwnerEntity owner, CancellationToken stoppingToken = default)
    {
        Context.EnsureWritable("Staging a DNS name claim");
        DnsNameOwnerEntity existing = await FindForWriteAsync(
            owner.ZoneId,
            owner.Name,
            stoppingToken
        );
        if (existing is null)
            await AddAsync(owner, stoppingToken);
        else if (!string.Equals(existing.Principal, owner.Principal, StringComparison.Ordinal))
            throw new ConflictException("The DNS name already has a different owner.");
    }

    /// <inheritdoc />
    public async Task DeleteAsync(
        Guid zoneId,
        string name,
        CancellationToken stoppingToken = default
    )
    {
        Context.EnsureWritable("Staging deletion of a DNS name claim");
        DnsNameOwnerEntity owner = await FindForWriteAsync(
            zoneId,
            DnsNameOwnerEntity.NormalizeName(name),
            stoppingToken
        );
        if (owner is not null)
            Remove(owner);
    }

    /// <inheritdoc />
    public async Task DeleteByZoneIdAsync(Guid zoneId, CancellationToken stoppingToken = default)
    {
        Context.EnsureWritable("Staging deletion of a zone's DNS name claims");
        await Set.Where(owner => owner.ZoneId == zoneId).LoadAsync(stoppingToken);
        Set.RemoveRange(Set.Local.Where(owner => owner.ZoneId == zoneId).ToList());
    }

    // Look at pending changes so a second claim in one save sees the first, and a claim can be
    // replaced after its deletion is staged.
    private async Task<DnsNameOwnerEntity> FindForWriteAsync(
        Guid zoneId,
        string normalizedName,
        CancellationToken stoppingToken
    )
    {
        DnsNameOwnerEntity owner =
            Set.Local.FirstOrDefault(candidate =>
                candidate.ZoneId == zoneId && candidate.Name == normalizedName
            )
            ?? await Set.SingleOrDefaultAsync(
                candidate => candidate.ZoneId == zoneId && candidate.Name == normalizedName,
                stoppingToken
            );

        return owner is not null && Context.Entry(owner).State != EntityState.Deleted
            ? owner
            : null;
    }
}
