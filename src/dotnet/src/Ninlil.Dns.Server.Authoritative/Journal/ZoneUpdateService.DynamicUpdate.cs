using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Update;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Journal;

/// <summary>Serializes RFC 2136 permission checks, prerequisites and writes with other zone changes.</summary>
public partial class ZoneUpdateService
{
    /// <inheritdoc />
    public async Task<DynamicUpdateResult> ApplyDynamicUpdateAsync(
        Guid zoneId,
        DnsQueryContext context,
        CancellationToken stoppingToken = default
    )
    {
        using IDisposable zoneLock = await zoneWriteSerializer.AcquireAsync(zoneId, stoppingToken);
        await using IUnitOfWorkTransaction transaction = transactions is null
            ? null
            : await transactions.BeginAsync(zoneId, stoppingToken);
        ZoneEntity zone = await zoneRepository.GetByIdAsync(zoneId, stoppingToken);
        DnsMessage request = context.Request;
        DnsQuestion question = request.Questions[0];
        if (zone is null || DnsName.Parse(zone.Name) != question.Name)
            return new(DnsResponseCodeEnum.NotAuthoritative);

        DynamicUpdatePermission permission = DynamicUpdatePermission.Authorize(zone, context);
        if (permission is null)
            return new(DnsResponseCodeEnum.Refused);

        // Only the existing HMAC path can operate without a transaction, and only when
        // it needs no ownership writes. Standalone MongoDB cannot commit claims with records.
        if (
            owners is null
            || (
                transaction is null
                && (permission.Principal is not null || !permission.CanOverrideOwner)
            )
        )
            return new(DnsResponseCodeEnum.ServerFailure);

        Dictionary<DnsName, DnsNameOwnerEntity> claims = [];
        foreach (DnsResourceRecord update in request.AuthorityRecords)
        {
            DnsName name = update.Name;
            if (claims.ContainsKey(name))
                continue;
            DnsNameOwnerEntity claim = await owners.GetAsync(
                zoneId,
                name.ToString(),
                stoppingToken
            );
            // Some database collations ignore trailing spaces. Never authorize or release a
            // different DNS name even when the storage engine considers the keys equivalent.
            if (claim is not null && DnsName.Parse(claim.Name) != name)
                return new(DnsResponseCodeEnum.Refused);
            if (
                claim is not null
                && !permission.CanOverrideOwner
                && (permission.Principal is null || permission.Principal != claim.Principal)
            )
                return new(DnsResponseCodeEnum.Refused);
            claims.Add(name, claim);
        }

        // Check all names before prerequisites so unauthorized clients learn nothing from
        // prerequisite failures. No write is staged until the complete update is valid.
        IReadOnlyList<RecordEntity> current = await recordRepository.ListByZoneIdAsync(
            zoneId,
            stoppingToken
        );
        if (!current.Any(record => record.Type == DnsResourceRecordTypeEnum.Soa))
            throw new InvalidOperationException(
                $"Zone '{zone.Name}' has no SOA record to increment."
            );
        DnsResponseCodeEnum result = DynamicUpdateProcessor.CheckPrerequisites(
            request.Answers,
            current,
            question.Name
        );
        if (result != DnsResponseCodeEnum.NoError)
            return new(result);
        result = DynamicUpdateProcessor.PrescanUpdateSection(
            request.AuthorityRecords,
            question.Class,
            question.Name
        );
        if (result != DnsResponseCodeEnum.NoError)
            return new(result);

        (List<RecordEntity> added, List<RecordEntity> removed) = DynamicUpdateProcessor.ComputeDiff(
            request.AuthorityRecords,
            current,
            zoneId,
            question.Name
        );
        bool cloud = zone.Type == ZoneTypeEnum.CloudPrimary;
        if (cloud && added.Any(record => !CloudZoneUpdatePolicy.IsPushable(record, zone.Name)))
            return new(DnsResponseCodeEnum.Refused);

        HashSet<Guid> removedIds = [.. removed.Select(record => record.Id)];
        HashSet<DnsName> occupied =
        [
            .. current
                .Where(record => !removedIds.Contains(record.Id))
                .Concat(added)
                .Select(record => DnsName.Parse(record.Name)),
        ];

        bool ownershipChanged = false;
        foreach ((DnsName name, DnsNameOwnerEntity claim) in claims)
        {
            if (claim is not null && !occupied.Contains(name))
            {
                if (transaction is null)
                    return new(DnsResponseCodeEnum.ServerFailure);
                await owners.DeleteAsync(zoneId, name.ToString(), stoppingToken);
                ownershipChanged = true;
            }
            else if (claim is null && permission.Principal is not null && occupied.Contains(name))
            {
                await owners.SetAsync(
                    new DnsNameOwnerEntity
                    {
                        Id = Guid.NewGuid(),
                        ZoneId = zoneId,
                        Name = name.ToString(),
                        Principal = permission.Principal,
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                    },
                    stoppingToken
                );
                ownershipChanged = true;
            }
        }

        // An identical secure registration can claim an unowned record without changing
        // any DNS answer. Only an answer change needs an SOA increment and a journal entry.
        if (added.Count == 0 && removed.Count == 0)
        {
            if (ownershipChanged)
                await SaveAsync(transaction, stoppingToken);
            return new(DnsResponseCodeEnum.NoError);
        }
        await ApplyLockedAsync(
            zoneId,
            added,
            removed,
            null,
            stoppingToken,
            transaction: transaction
        );
        return new(DnsResponseCodeEnum.NoError, cloud, added.Count, removed.Count);
    }
}
