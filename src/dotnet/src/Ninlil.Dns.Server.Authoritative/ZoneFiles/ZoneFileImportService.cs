using System.Buffers.Binary;
using System.Text.Json.Serialization;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.MasterFile;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Dns.Server.Authoritative.Transfer;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.ZoneFiles;

/// <summary>Plans master-file changes and publishes successful imports through the journal and zone event.</summary>
public sealed class ZoneFileImportService(
    IZoneRepository zones,
    IRecordRepository records,
    IZoneChangeJournalRepository journal,
    IUnitOfWork unitOfWork,
    IZoneWriteSerializer serializer,
    IZoneWriteTransactionFactory transactions,
    ZoneUpdateService zoneUpdates,
    IDnsServerEventPublisher events
)
{
    /// <summary>Imports into an existing editable zone or creates a primary zone from the origin.</summary>
    public async Task<ZoneFileImportResult> ImportAsync(
        Guid? zoneId,
        string text,
        string originText,
        ZoneFileImportMode mode,
        bool dryRun,
        CancellationToken stoppingToken
    )
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ValidationException("Supply the contents of a DNS master file.");

        DnsName suppliedOrigin = null;
        if (originText is not null && !DnsName.TryParse(originText, out suppliedOrigin))
            throw new ValidationException("The supplied origin is not a valid DNS name.");

        if (zoneId is not Guid id)
            return await CreateAsync(Read(text, suppliedOrigin), dryRun, stoppingToken);

        // The lock covers reading the current zone and planning its removals. The SOA
        // update and journal must commit against the same generation used for that plan.
        using IDisposable zoneLock = await serializer.AcquireAsync(id, stoppingToken);
        await using IUnitOfWorkTransaction transaction = dryRun
            ? null
            : await transactions.BeginAsync(id, stoppingToken);

        ZoneEntity zone = await GetZoneAsync(id, stoppingToken);
        if (zone.Type is not (ZoneTypeEnum.Primary or ZoneTypeEnum.CloudPrimary))
            throw new ValidationException("Import is available for primary zones.");

        DnsName origin = DnsName.Parse(zone.Name);
        MasterFileReadResult file = Read(text, suppliedOrigin ?? origin);
        IReadOnlyList<RecordEntity> existing = await records.ListByZoneIdAsync(id, stoppingToken);
        var plan = Plan(zone, origin, file, existing, mode, stoppingToken);
        ZoneFileImportResult result = Result(id, origin, plan, dryRun);
        if (
            dryRun
            || (plan.Added.Count == 0 && plan.Removed.Count == 0 && plan.ReplacementSoa is null)
        )
            return result;

        RequireTransaction(transaction);
        if (existing.Count == 0)
            await BootstrapAsync(zone, plan.Added, transaction, stoppingToken);
        else
            await zoneUpdates.ApplyImportLockedAsync(
                id,
                plan.Added,
                plan.Removed,
                plan.NewSerial,
                stoppingToken,
                plan.ReplacementSoa,
                transaction
            );
        return result;
    }

    /// <summary>Writes persisted records with their zone origin in master-file presentation format.</summary>
    public async Task<string> ExportAsync(Guid id, CancellationToken stoppingToken)
    {
        // Read the record set after waiting for any in-process import or record update.
        using IDisposable zoneLock = await serializer.AcquireAsync(id, stoppingToken);
        ZoneEntity zone = await GetZoneAsync(id, stoppingToken);
        IReadOnlyList<RecordEntity> list = await records.ListByZoneIdAsync(id, stoppingToken);
        List<DnsResourceRecord> wire = [];
        foreach (RecordEntity row in list.Where(record => !record.HasAnswerPolicy()))
        {
            stoppingToken.ThrowIfCancellationRequested();
            wire.Add(ToWire(row));
        }

        return MasterFileWriter.Write(DnsName.Parse(zone.Name), wire);
    }

    private async Task<ZoneFileImportResult> CreateAsync(
        MasterFileReadResult file,
        bool dryRun,
        CancellationToken stoppingToken
    )
    {
        DnsName origin = file.Origin?.ToCanonicalLower();
        if (origin is null || origin.IsRoot)
            throw new ValidationException(
                "Supply a non-root zone origin in the request or in $ORIGIN."
            );

        ZoneEntity zone = new()
        {
            Id = Guid.NewGuid(),
            Name = CheckedName(origin, "zone origin", 0),
            Type = ZoneTypeEnum.Primary,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };
        var plan = Plan(zone, origin, file, [], ZoneFileImportMode.Replace, stoppingToken);
        // MongoDB serializes competing creates through the creation transaction. Relational
        // providers also enforce uniqueness on the normalized name stored by imports.
        using IDisposable creationLock = await serializer.AcquireAsync(Guid.Empty, stoppingToken);
        await using IUnitOfWorkTransaction transaction = dryRun
            ? null
            : await transactions.BeginCreationAsync(zone.Id, stoppingToken);
        await EnsureNameAvailableAsync(origin, stoppingToken);
        if (dryRun)
            return Result(null, origin, plan, dryRun: true);

        RequireTransaction(transaction);
        await zones.AddAsync(zone, stoppingToken);
        await BootstrapAsync(zone, plan.Added, transaction, stoppingToken);
        return Result(zone.Id, origin, plan, dryRun: false);
    }

    private async Task EnsureNameAvailableAsync(DnsName origin, CancellationToken stoppingToken)
    {
        // Equivalent DNS names may already be stored with a terminal dot or a different case.
        const int size = 128;
        for (int skip = 0; ; skip += size)
        {
            IReadOnlyList<ZoneEntity> page = await zones.SearchAsync(skip, size, stoppingToken);
            if (page.Any(zone => DnsName.TryParse(zone.Name, out DnsName name) && name == origin))
                throw new ConflictException($"A zone named '{origin}' already exists.");
            if (page.Count < size)
                return;
        }
    }

    private async Task BootstrapAsync(
        ZoneEntity zone,
        IReadOnlyList<RecordEntity> added,
        IUnitOfWorkTransaction transaction,
        CancellationToken stoppingToken
    )
    {
        await ZoneUpdateService.StageBootstrapAsync(zone, added, records, journal, stoppingToken);
        await unitOfWork.SaveChangesAsync(stoppingToken);
        await transaction.CommitAsync(stoppingToken);
        events.Publish(new DnsZoneChangedEvent(DateTimeOffset.UtcNow, zone.Id, zone.Name));
    }

    private async Task<ZoneEntity> GetZoneAsync(Guid id, CancellationToken stoppingToken) =>
        await zones.GetByIdAsync(id, stoppingToken)
        ?? throw new NotFoundException("Zone", id.ToString());

    private static void RequireTransaction(IUnitOfWorkTransaction transaction)
    {
        if (transaction is null)
            throw new ValidationException(
                "Applying zone file changes requires transactional storage."
            );
    }

    private static MasterFileReadResult Read(string text, DnsName origin)
    {
        MasterFileReadResult file = MasterFileReader.Read(text, origin);
        if (file.Errors.Count > 0)
            throw new ValidationException(
                string.Join(
                    "\n",
                    file.Errors.Take(20)
                        .Select(error =>
                            error.Line > 0 ? $"Line {error.Line}: {error.Message}" : error.Message
                        )
                )
            );

        return file;
    }

    private static ImportPlan Plan(
        ZoneEntity zone,
        DnsName origin,
        MasterFileReadResult file,
        IReadOnlyList<RecordEntity> existing,
        ZoneFileImportMode mode,
        CancellationToken stoppingToken
    )
    {
        // A wire-identical private row cannot stand in for a public row or be removed by replace.
        var prior = existing.Where(record => !record.HasAnswerPolicy()).ToLookup(ToWire);
        // RFC 2181 §5 defines record identity independently of TTL. Merge
        // preserves a record and its existing TTL when that identity matches.
        HashSet<DnsResourceRecord> existingIdentities =
            mode == ZoneFileImportMode.Merge
                ? prior.Select(group => Identity(group.Key)).ToHashSet()
                : [];
        HashSet<DnsResourceRecord> desired = [];
        Dictionary<RecordSetKey, (uint Ttl, int Line)> fileTtls = [];
        List<RecordEntity> added = [];
        List<RecordEntity> removed = [];
        HashSet<RecordSetKey> changedSets = [];
        SortedSet<string> warnings = new(StringComparer.Ordinal);
        DnsResourceRecord incomingSoa = null;
        for (int index = 0; index < file.Records.Count; index++)
        {
            stoppingToken.ThrowIfCancellationRequested();
            DnsResourceRecord record = file.Records[index];
            int line = index < file.RecordLines.Count ? file.RecordLines[index] : 0;
            CheckedName(record.Name, "record owner", line);
            if (
                record.Name.Labels.Count < origin.Labels.Count
                || record.Name.Suffix(record.Name.Labels.Count - origin.Labels.Count) != origin
            )
                throw AtLine(line, $"Record '{record.Name}' is outside the zone '{origin}'.");

            if (zone.IsDnssecSigned && IsGeneratedBySigning(record.Type))
            {
                warnings.Add($"Skipped {record.Type} because Ninlil signs this zone.");
                continue;
            }

            (RecordEntity row, DnsResourceRecord normalized) = Decode(record, zone.Id, line);
            if (record.Type == DnsResourceRecordTypeEnum.Soa)
            {
                if (record.Name != origin || incomingSoa is not null)
                    throw AtLine(line, "A master file may contain only one SOA, at the zone apex.");
                // Keep the stored apex spelling so the SOA lookup follows the zone name.
                row.Name = zone.Name;
                incomingSoa = normalized;
                if (existing.Count == 0)
                    added.Add(row);
            }
            else
            {
                RecordSetKey key = RecordSetKey.From(normalized);
                if (fileTtls.TryGetValue(key, out var first) && first.Ttl != normalized.TimeToLive)
                    throw AtLine(
                        line,
                        $"The {key.Type} record set at '{key.Owner}' contains conflicting TTL values."
                    );
                fileTtls.TryAdd(key, (normalized.TimeToLive, line));

                if (!desired.Add(normalized) || prior.Contains(normalized))
                    continue;
                if (existingIdentities.Contains(Identity(normalized)))
                {
                    warnings.Add("Merge keeps existing TTLs for matching records.");
                    continue;
                }
                added.Add(row);
                changedSets.Add(key);
            }
        }

        if ((mode == ZoneFileImportMode.Replace || existing.Count == 0) && incomingSoa is null)
            throw new ValidationException("The master file must contain an SOA at the zone apex.");

        RecordEntity storedSoa = existing.SingleOrDefault(row =>
            row.Type == DnsResourceRecordTypeEnum.Soa
        );
        if (existing.Count != 0 && storedSoa is null)
            throw new ValidationException("This zone has records but no SOA.");

        if (mode == ZoneFileImportMode.Replace)
        {
            foreach (var group in prior)
            {
                if (group.Key.Type == DnsResourceRecordTypeEnum.Soa)
                    continue;

                foreach (RecordEntity row in group)
                {
                    if (desired.Contains(group.Key))
                        continue;
                    if (row.ManagedByFeature is not null)
                        warnings.Add("Records managed by another Ninlil feature are preserved.");
                    else
                        removed.Add(row);
                }
            }
        }

        if (changedSets.Count > 0)
        {
            var removedIds = removed.Select(row => row.Id).ToHashSet();
            // Check affected answers only. An unrelated pre-existing set with inconsistent
            // TTLs does not prevent fixing other names.
            foreach (var group in prior)
            {
                RecordSetKey key = RecordSetKey.From(group.Key);
                if (
                    changedSets.Contains(key)
                    && group.Key.TimeToLive != fileTtls[key].Ttl
                    && group.Any(row => !row.IsDisabled && !removedIds.Contains(row.Id))
                )
                    throw AtLine(
                        fileTtls[key].Line,
                        $"The {key.Type} record set at '{key.Owner}' has a different TTL in the zone."
                    );
            }
        }

        uint? serial = null;
        DnsResourceRecord replacement = null;
        if (storedSoa is not null && mode == ZoneFileImportMode.Replace && incomingSoa is not null)
        {
            DnsResourceRecord currentSoa = ToWire(storedSoa);
            SoaRecordData oldData = (SoaRecordData)
                DnsRecordDataCodecRegistry.Decode(currentSoa.Type, currentSoa.Data);
            SoaRecordData newData = (SoaRecordData)
                DnsRecordDataCodecRegistry.Decode(incomingSoa.Type, incomingSoa.Data);
            if (SoaSerialArithmetic.IsGreaterThan(newData.Serial, oldData.Serial))
                serial = newData.Serial;

            if (
                serial.HasValue
                || oldData != (newData with { Serial = oldData.Serial })
                || incomingSoa.TimeToLive != currentSoa.TimeToLive
            )
                replacement = incomingSoa;
        }

        return new(
            added,
            removed,
            existing.Count - removed.Count - (replacement is null ? 0 : 1),
            warnings.ToArray(),
            serial,
            replacement
        );
    }

    private static bool IsGeneratedBySigning(DnsResourceRecordTypeEnum type) =>
        type
            is DnsResourceRecordTypeEnum.RrSig
                or DnsResourceRecordTypeEnum.Nsec
                or DnsResourceRecordTypeEnum.Nsec3
                or DnsResourceRecordTypeEnum.Nsec3Param
                or DnsResourceRecordTypeEnum.DnsKey;

    private static DnsResourceRecord Identity(DnsResourceRecord record) =>
        new(record.Name, record.Type, record.Class, 0, record.Data);

    /// <summary>Groups records by answer set, using the covered type for each RRSIG set.</summary>
    private readonly record struct RecordSetKey(
        DnsName Owner,
        DnsResourceRecordTypeEnum Type,
        DnsClassEnum Class,
        ushort CoveredType
    )
    {
        /// <summary>Builds the key used to compare TTLs within one answer set.</summary>
        public static RecordSetKey From(DnsResourceRecord record) =>
            new(
                record.Name,
                record.Type,
                record.Class,
                record.Type == DnsResourceRecordTypeEnum.RrSig && record.Data.Length >= 2
                    ? BinaryPrimitives.ReadUInt16BigEndian(record.Data)
                    : (ushort)0
            );
    }

    private static string CheckedName(DnsName name, string field, int line)
    {
        string value = name.ToString()[..^1];
        if (value.Length > 255)
            throw AtLine(line, $"The {field} is longer than the 255-character storage limit.");
        return value;
    }

    private static ValidationException AtLine(int line, string message) =>
        new(line > 0 ? $"Line {line}: {message}" : message);

    private static (RecordEntity Row, DnsResourceRecord Normalized) Decode(
        DnsResourceRecord wire,
        Guid id,
        int line
    )
    {
        try
        {
            RecordEntity row =
                RecordEntityCodec.FromWireRecord(wire, id)
                ?? throw AtLine(line, $"Record type {wire.Type} cannot be stored in a zone.");
            DnsResourceRecord normalized = ToWire(row);
            // Some wire codecs decode incomplete data or replace invalid text. Preserve every
            // octet before staging a write so generic RDATA stays lossless.
            if (!normalized.Data.AsSpan().SequenceEqual(wire.Data))
                throw AtLine(
                    line,
                    $"Record '{wire.Name}' contains {wire.Type} data that cannot be stored without changing it."
                );
            return (row, normalized);
        }
        catch (Exception exception)
            when (exception
                    is FormatException
                        or ArgumentException
                        or InvalidOperationException
                        or IndexOutOfRangeException
            )
        {
            throw AtLine(line, $"Invalid {wire.Type} data for '{wire.Name}': {exception.Message}");
        }
    }

    private static DnsResourceRecord ToWire(RecordEntity row) =>
        RecordEntityCodec.ToWireRecord(row, DnsName.Parse(row.Name))
        ?? throw new ValidationException(
            $"Record type {row.Type} for '{row.Name}' cannot be written as DNS data."
        );

    private static ZoneFileImportResult Result(
        Guid? id,
        DnsName origin,
        ImportPlan plan,
        bool dryRun
    ) =>
        new(
            id,
            origin.ToString(),
            plan.Added.Count + (plan.ReplacementSoa is null ? 0 : 1),
            plan.Removed.Count + (plan.ReplacementSoa is null ? 0 : 1),
            plan.Unchanged,
            plan.Warnings,
            dryRun
        );

    /// <summary>The tracked delta and any SOA content change, calculated before staging writes.</summary>
    private sealed record ImportPlan(
        IReadOnlyList<RecordEntity> Added,
        IReadOnlyList<RecordEntity> Removed,
        int Unchanged,
        IReadOnlyList<string> Warnings,
        uint? NewSerial,
        DnsResourceRecord ReplacementSoa
    );
}

/// <summary>Controls whether a zone file adds records or also removes unlisted records.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ZoneFileImportMode>))]
public enum ZoneFileImportMode
{
    /// <summary>Adds records while retaining all existing records and the existing SOA.</summary>
    Merge,

    /// <summary>Replaces zone records while keeping rows owned by other features.</summary>
    Replace,
}

/// <summary>Reports the record changes calculated for the imported file.</summary>
/// <param name="ZoneId">The target zone ID, or null for a preview of a new zone.</param>
/// <param name="Origin">The target zone's absolute DNS name.</param>
/// <param name="Added">The number of records added by the plan.</param>
/// <param name="Removed">The number of records removed by the plan.</param>
/// <param name="Unchanged">The number of existing records retained by the plan.</param>
/// <param name="Warnings">Notices about records skipped or retained by zone policy.</param>
/// <param name="DryRun">Whether the operation returned a preview without applying the plan.</param>
public sealed record ZoneFileImportResult(
    Guid? ZoneId,
    string Origin,
    int Added,
    int Removed,
    int Unchanged,
    IReadOnlyList<string> Warnings,
    bool DryRun
);
