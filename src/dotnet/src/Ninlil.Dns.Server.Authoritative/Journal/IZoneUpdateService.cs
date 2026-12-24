using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Journal;

/// <summary>
///     This interface is the path every change to a zone's records should go through. In one
///     save it changes the records, advances the SOA serial and writes a journal entry to
///     <see cref="Data.Abstractions.Repository.IZoneChangeJournalRepository" /> (which IXFR
///     reads), then publishes <see cref="Core.Events.DnsZoneChangedEvent" />. Each journal entry
///     also records the SOA the zone had before the change and the SOA it has after it. Callers
///     such as the REST API, dynamic update and zone transfer pulls use it rather than writing to
///     <see cref="Data.Abstractions.Repository.IRecordRepository" /> and risking a missed step.
/// </summary>
public interface IZoneUpdateService
{
    /// <summary>
    ///     Removes at most <paramref name="max" /> expired dynamic records under the zone lock.
    ///     Returns the deletion count and whether the candidate batch was full, or null for a missing zone.
    /// </summary>
    Task<(int Deleted, bool MayHaveMore)?> ScavengeBatchAsync(
        Guid zoneId,
        int max,
        CancellationToken stoppingToken = default
    ) => throw new NotSupportedException("This implementation does not support record scavenging.");

    /// <summary>
    ///     Checks authorization, name ownership and prerequisites on the primary under the zone
    ///     lock, then applies an RFC 2136 UPDATE and its ownership changes in one unit of work.
    /// </summary>
    Task<DynamicUpdateResult> ApplyDynamicUpdateAsync(
        Guid zoneId,
        DnsQueryContext context,
        CancellationToken stoppingToken = default
    ) => throw new NotSupportedException("This implementation does not accept RFC 2136 updates.");

    /// <summary>
    ///     This method applies record additions and removals as one change: the SOA serial is
    ///     advanced, a journal entry records what changed, and after saving
    ///     <see cref="Core.Events.DnsZoneChangedEvent" /> is published so the caches reload.
    /// </summary>
    /// <param name="zoneId">The identifier of the zone to change.</param>
    /// <param name="recordsToAdd">The records to add. May be empty.</param>
    /// <param name="recordsToRemove">
    ///     The records to remove. They must be the tracked entity instances; removing a detached
    ///     copy would not affect the database.
    /// </param>
    /// <param name="explicitNewSerial">
    ///     The new serial, or <see langword="null" /> to add one to the current serial. A secondary
    ///     applying a transfer passes the primary's serial so the two stay equal.
    /// </param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <param name="replacementSoa">
    ///     The primary's SOA record after the change, or <see langword="null" /> to keep the
    ///     stored SOA's fields. A secondary applying a transfer passes it so the stored SOA (all
    ///     seven fields and the TTL) equals the primary's; the serial is still
    ///     <paramref name="explicitNewSerial" /> when that is set.
    /// </param>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when <paramref name="zoneId" /> does not name an existing zone, or that zone
    ///     has no SOA record to advance.
    /// </exception>
    Task ApplyChangesAsync(
        Guid zoneId,
        IReadOnlyList<RecordEntity> recordsToAdd,
        IReadOnlyList<RecordEntity> recordsToRemove,
        uint? explicitNewSerial = null,
        CancellationToken stoppingToken = default,
        DnsResourceRecord replacementSoa = null
    );

    /// <summary>
    ///     This method stores a zone's first set of records, which <see cref="ApplyChangesAsync" />
    ///     cannot do because it needs an existing SOA to advance. Used, for example, when a
    ///     secondary completes its first pull.
    /// </summary>
    /// <param name="zoneId">The identifier of the zone to provision.</param>
    /// <param name="records">
    ///     Every record the zone starts with, including its SOA record.
    /// </param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when <paramref name="zoneId" /> does not name an existing zone, that zone
    ///     already has records, or <paramref name="records" /> has no SOA record.
    /// </exception>
    Task BootstrapZoneAsync(
        Guid zoneId,
        IReadOnlyList<RecordEntity> records,
        CancellationToken stoppingToken = default
    );

    /// <summary>
    ///     This method edits one record in place, as the REST record PUT and PATCH endpoints do.
    ///     Unlike a remove-and-add through <see cref="ApplyChangesAsync" />, it keeps the record's
    ///     <see cref="EntityBase.Id" />, which REST clients expect to survive an edit. It still
    ///     journals the before and after versions, which IXFR in
    ///     <see cref="Transfer.ZoneTransferService" /> needs.
    /// </summary>
    /// <param name="zoneId">The identifier of the zone the record belongs to.</param>
    /// <param name="recordId">The identifier of the record to edit.</param>
    /// <param name="applyEdit">
    ///     A callback that changes the tracked record, called after the pre-edit snapshot is taken.
    /// </param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when <paramref name="zoneId" /> does not name an existing zone, that zone has no
    ///     SOA record to advance, or <paramref name="recordId" /> does not name an existing record
    ///     in that zone, or the edit changes the record's type to or from SOA or renames the SOA
    ///     record (message starts with "An edit cannot change"; nothing is saved).
    /// </exception>
    Task ApplyRecordEditAsync(
        Guid zoneId,
        Guid recordId,
        Action<RecordEntity> applyEdit,
        CancellationToken stoppingToken = default
    );

    /// <summary>
    ///     Removes the record by ID and journals its removed version. Takes the zone's write
    ///     lock before reading the row so a concurrent edit cannot leave stale IXFR data.
    /// </summary>
    /// <param name="zoneId">The zone that owns the record.</param>
    /// <param name="recordId">The record to remove.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <exception cref="InvalidOperationException">
    ///     The record does not exist in the zone, is its SOA, or the zone has no usable SOA.
    /// </exception>
    Task ApplyRecordRemovalAsync(
        Guid zoneId,
        Guid recordId,
        CancellationToken stoppingToken = default
    );

    /// <summary>
    ///     This method advances a zone's SOA serial without changing any records. The scheduled
    ///     re-sign (<see cref="Dnssec.SignedZoneCache.ResignForScheduledExpiryAsync" />) uses it,
    ///     because new RRSIGs are a change secondaries must notice. Do not use it for record
    ///     changes; <see cref="ApplyChangesAsync" /> and <see cref="ApplyRecordEditAsync" />
    ///     journal a replayable diff.
    ///     <para>
    ///         The journal entry's added and removed lists are empty (<c>"[]"</c>, as for
    ///         <see cref="BootstrapZoneAsync" />): every re-sign recomputes all RRSIGs, so there is
    ///         no useful diff. <see cref="Transfer.ZoneTransferService" /> therefore always answers
    ///         IXFR for a signed zone with a full transfer.
    ///     </para>
    /// </summary>
    /// <param name="zoneId">The identifier of the zone whose serial to advance.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <exception cref="InvalidOperationException">
    ///     Thrown when <paramref name="zoneId" /> does not name an existing zone, or that zone has
    ///     no SOA record to advance.
    /// </exception>
    Task BumpSerialForDnssecResignAsync(Guid zoneId, CancellationToken stoppingToken = default);
}

/// <summary>Reports the DNS result and whether a committed change needs a cloud provider push.</summary>
public readonly record struct DynamicUpdateResult(
    DnsResponseCodeEnum Code,
    bool RequestCloudSync = false,
    int Added = 0,
    int Removed = 0
);
