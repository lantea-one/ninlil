using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Journal;

/// <summary>Removes an operator-selected record and journals its committed contents.</summary>
public partial class ZoneUpdateService
{
    /// <inheritdoc />
    public async Task ApplyRecordRemovalAsync(
        Guid zoneId,
        Guid recordId,
        CancellationToken stoppingToken = default
    )
    {
        // Read the record under the write lock so IXFR removes the same version as storage.
        using IDisposable zoneLock = await zoneWriteSerializer.AcquireAsync(zoneId, stoppingToken);
        await using IUnitOfWorkTransaction transaction = transactions is null
            ? null
            : await transactions.BeginAsync(zoneId, stoppingToken);

        RecordEntity record = await recordRepository.GetByIdAsync(recordId, stoppingToken);
        if (record is null || record.ZoneId != zoneId)
            throw new InvalidOperationException(
                $"No record with id '{recordId}' exists in zone '{zoneId}'."
            );
        if (record.Type == DnsResourceRecordTypeEnum.Soa)
            throw new InvalidOperationException(
                "A zone's own SOA record cannot be deleted directly; delete the zone itself instead."
            );

        await ApplyLockedAsync(
            zoneId,
            [],
            [record],
            explicitNewSerial: null,
            stoppingToken,
            transaction: transaction
        );
    }
}
