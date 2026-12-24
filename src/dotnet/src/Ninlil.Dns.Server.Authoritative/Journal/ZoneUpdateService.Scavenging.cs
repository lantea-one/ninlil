using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Journal;

/// <summary>Removes stale records with the same serialization and journal as dynamic updates.</summary>
public partial class ZoneUpdateService
{
    /// <inheritdoc />
    public async Task<(int Deleted, bool MayHaveMore)?> ScavengeBatchAsync(
        Guid zoneId,
        int max,
        CancellationToken stoppingToken = default
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        using IDisposable zoneLock = await zoneWriteSerializer.AcquireAsync(zoneId, stoppingToken);
        await using IUnitOfWorkTransaction transaction = transactions is null
            ? null
            : await transactions.BeginAsync(zoneId, stoppingToken);
        ZoneEntity zone = await zoneRepository.GetByIdAsync(zoneId, stoppingToken);
        if (zone is null)
            return null;
        if (
            !zone.AgingEnabled
            || zone.Type is not (ZoneTypeEnum.Primary or ZoneTypeEnum.CloudPrimary)
        )
            return (0, false);
        if (transaction is null || owners is null)
            throw new InvalidOperationException(
                "DNS scavenging requires transactional record and ownership storage."
            );
        if (
            zone.AgingNoRefreshInterval <= TimeSpan.Zero
            || zone.AgingRefreshInterval <= TimeSpan.Zero
        )
            throw new InvalidOperationException(
                "Both DNS record aging intervals must be positive."
            );

        // Compute the cutoff after taking the lock so a registration committed while the
        // scavenger waited cannot be deleted on the strength of a stale timestamp.
        DateTimeOffset cutoff =
            clock.GetUtcNow() - zone.AgingNoRefreshInterval - zone.AgingRefreshInterval;
        IReadOnlyList<RecordEntity> candidates = await recordRepository.ListScavengeableAsync(
            zoneId,
            cutoff,
            max,
            stoppingToken
        );
        if (candidates.Count == 0)
            return (0, false);

        // Restored rows can carry an old timestamp even on static policy addresses or apex name servers.
        DnsName apex = DnsName.Parse(zone.Name);
        List<RecordEntity> expired = [];
        foreach (RecordEntity record in candidates)
        {
            if (
                record.HasAnswerPolicy()
                || (
                    record.Type == DnsResourceRecordTypeEnum.NS
                    && DnsName.Parse(record.Name) == apex
                )
            )
            {
                record.DynamicRefreshedUtc = null;
                recordRepository.Update(record);
            }
            else
                expired.Add(record);
        }
        if (expired.Count == 0)
        {
            await SaveAsync(transaction, stoppingToken);
            return (0, candidates.Count == max);
        }

        HashSet<DnsName> claimed = [];
        foreach (DnsName name in expired.Select(record => DnsName.Parse(record.Name)).Distinct())
        {
            DnsNameOwnerEntity claim = await owners.GetAsync(
                zoneId,
                name.ToString(),
                stoppingToken
            );
            // A storage collation can equate distinct DNS names that differ in trailing spaces.
            if (claim is not null && DnsName.Parse(claim.Name) == name)
                claimed.Add(name);
        }

        // The REST API accepts alternate presentation escapes. Compare DNS names, including
        // static and managed siblings, before releasing the last record's claim.
        if (claimed.Count > 0)
        {
            HashSet<Guid> removed = [.. expired.Select(record => record.Id)];
            const int pageSize = 512;
            for (int skip = 0; claimed.Count > 0; skip += pageSize)
            {
                IReadOnlyList<RecordEntity> page = await recordRepository.SearchByZoneIdAsync(
                    zoneId,
                    skip,
                    pageSize,
                    stoppingToken
                );
                foreach (RecordEntity record in page)
                    if (!removed.Contains(record.Id) && !record.HasAnswerPolicy())
                        claimed.Remove(DnsName.Parse(record.Name));
                if (page.Count < pageSize)
                    break;
            }
            foreach (DnsName name in claimed)
                await owners.DeleteAsync(zoneId, name.ToString(), stoppingToken);
        }
        await ApplyLockedAsync(zoneId, [], expired, null, stoppingToken, transaction: transaction);
        return (expired.Count, candidates.Count == max);
    }
}
