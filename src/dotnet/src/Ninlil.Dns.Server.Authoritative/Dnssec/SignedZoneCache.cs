using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Dnssec;

/// <summary>
///     This class holds every signed zone's <see cref="SignedZoneData" /> in memory, next to
///     <see cref="Cache.AuthoritativeZoneCache" />'s record data. Primary and CloudPrimary zones
///     are signed here with <see cref="IZoneSigningService" />; Secondary, SecondaryCatalog and
///     CloudSecondary zones have their transferred DNSSEC records read back from storage (see
///     <see cref="TransferredSignedZoneDataBuilder" />). The resolver and zone transfer read it
///     through <see cref="GetSignedData" />. It loads every zone at startup, and reloads a zone on
///     <see cref="DnsZoneChangedEvent" /> (<see cref="SignedZoneChangedEventSubscriber" />), on
///     the re-signing schedule, on key rollover steps and when
///     <see cref="Cache.ZoneCacheBackstopService" /> finds that another instance changed it.
///     <para>
///         A reload that changes which keys of a zone get a DS record (<see cref="DelegationDsKeys" />)
///         also re-signs the closest parent hosted here (<see cref="LocalParentLocator" />), because
///         the parent generates that DS when it is signed. This covers every key change an
///         operator makes, whatever path made it, as long as the zone is reloaded afterwards.
///     </para>
/// </summary>
/// <param name="scopeFactory">
///     The factory used to reach the repositories and signing service, one scope per load so no
///     database context is held longer than one zone.
/// </param>
/// <param name="logger">The logger this cache records a single zone's signing failure to.</param>
/// <param name="eventPublisher">
///     The publisher for <see cref="DnssecZoneResigningCompletedEvent" />, raised after each
///     successful local signing. With <see langword="null" />, nothing is published.
/// </param>
/// <param name="zoneCache">
///     The cache of the zones hosted here, read to find a zone's local parent. With
///     <see langword="null" />, no parent is re-signed.
/// </param>
public sealed class SignedZoneCache(
    IServiceScopeFactory scopeFactory,
    ILogger<SignedZoneCache> logger,
    IDnsServerEventPublisher eventPublisher = null,
    AuthoritativeZoneCache zoneCache = null
) : IHostedService
{
    /// <summary>
    ///     This field contains the zones signed here (Primary and CloudPrimary), keyed by ID. Only
    ///     these appear in <see cref="CachedZoneIds" />, which the re-signing and key rollover
    ///     services walk.
    /// </summary>
    private readonly ConcurrentDictionary<Guid, SignedZoneData> _signedZonesByZoneId = new();

    /// <summary>
    ///     This field contains the IDs of zones that are marked signed and signed here, but have
    ///     no key that can sign, including a zone whose keys are all Removed or that has none (<see cref="IZoneSigningService.SignZoneAsync" /> returned
    ///     <see langword="null" />). They have no entry in <see cref="_signedZonesByZoneId" />, so
    ///     they are served unsigned, yet <see cref="CachedZoneIds" /> still lists them: the
    ///     rollover and re-signing services keep visiting them, so adding or rolling to a key with
    ///     a permitted algorithm makes the zone signed again.
    /// </summary>
    private readonly ConcurrentDictionary<Guid, byte> _unsignableZoneIds = new();

    /// <summary>
    ///     This field contains secondary zones whose DNSSEC records arrived signed by a zone
    ///     transfer (Secondary, SecondaryCatalog, CloudSecondary), rebuilt by
    ///     <see cref="TransferredSignedZoneDataBuilder" />. They are kept apart so
    ///     <see cref="CachedZoneIds" /> never lists them: this server has no keys to re-sign them
    ///     and must not bump the serial of a zone it does not own. <see cref="GetSignedData" />
    ///     reads both dictionaries.
    /// </summary>
    private readonly ConcurrentDictionary<Guid, SignedZoneData> _transferredSignedZonesByZoneId =
        new();

    /// <summary>
    ///     This field contains, for each zone that gives its parent DS records
    ///     (<see cref="DelegationDsKeys.ContributesDs" />), its name and the
    ///     <see cref="DelegationDsKeys.Fingerprint" /> of its keys as of the last reload whose
    ///     parent re-sign succeeded. A zone that stops contributing (unsigned, deleted) loses its
    ///     entry once its parent has been re-signed; until then the entry stays, so a failed
    ///     parent re-sign is retried at the next reload. The name is kept because a deleted or
    ///     renamed zone can no longer be read under its old name.
    /// </summary>
    private readonly ConcurrentDictionary<
        Guid,
        (DnsName Name, string Fingerprint)
    > _delegationDsStateByZoneId = new();

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // A plain scope reads the primary. This cache is loaded at startup, after a zone or key
        // change and when ZoneCacheBackstopService finds a zone another instance changed. Each
        // of those follows a write that a replica may not have yet. Do not use
        // CreateReplicaReadScope here.
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IZoneRepository zoneRepository =
            scope.ServiceProvider.GetRequiredService<IZoneRepository>();

        // Sign zones this server is the source for: Primary, and CloudPrimary (pushed to the
        // cloud provider from here). Secondary zones arrive already signed by their primary and
        // are loaded by the second loop below.
        IReadOnlyList<ZoneEntity> signedZones = await zoneRepository.ListAsync(
            zone =>
                !zone.IsDisabled
                && (zone.Type == ZoneTypeEnum.Primary || zone.Type == ZoneTypeEnum.CloudPrimary)
                && zone.IsDnssecSigned,
            cancellationToken
        );

        // TrySignAndStoreAsync logs failures, so one bad zone (a corrupt key, for example) does
        // not stop the others.
        foreach (ZoneEntity zone in signedZones)
        {
            await TrySignAndStoreAsync(zone.Id, zone.Name, cancellationToken);

            // Record the starting point only. Each parent signs from the database, which already
            // holds every child's keys.
            CommitDelegationDsState(
                zone.Id,
                await ComputeDelegationDsStateAsync(zone, cancellationToken)
            );
        }

        // Load signed secondary zones already in storage, or they would serve no RRSIGs until
        // their next transfer.
        //
        // The type check is spelled out instead of calling IsTransferredSignedZoneType because
        // EF Core cannot translate a C# method call to SQL and throws at query time.
        IReadOnlyList<ZoneEntity> transferredSignedZones = await zoneRepository.ListAsync(
            zone =>
                !zone.IsDisabled
                && zone.IsDnssecSigned
                && (
                    zone.Type == ZoneTypeEnum.Secondary
                    || zone.Type == ZoneTypeEnum.SecondaryCatalog
                    || zone.Type == ZoneTypeEnum.CloudSecondary
                ),
            cancellationToken
        );

        foreach (ZoneEntity zone in transferredSignedZones)
            await TryLoadTransferredSignedDataAsync(zone.Id, zone.Name, cancellationToken);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    ///     This method returns a zone's signed content from either dictionary, so
    ///     <see cref="Resolution.AuthoritativeQueryResolver" /> and
    ///     <see cref="Transfer.ZoneTransferService" /> do not need to know which kind of zone it
    ///     is.
    /// </summary>
    /// <param name="zoneId">The identifier of the zone to look up.</param>
    /// <returns>
    ///     The zone's signed content, or <see langword="null" /> if the zone is not signed or has
    ///     not been signed (or, for a secondary, transferred) yet.
    /// </returns>
    public SignedZoneData GetSignedData(Guid zoneId) =>
        _signedZonesByZoneId.TryGetValue(zoneId, out SignedZoneData signedData)
            ? signedData
            : _transferredSignedZonesByZoneId.GetValueOrDefault(zoneId);

    /// <summary>
    ///     This property contains the IDs of the zones signed here (not the transferred ones),
    ///     including those marked signed that have no key able to sign and are served unsigned.
    ///     <see cref="DnssecResigningBackgroundService" /> and
    ///     <see cref="DnssecKeyRolloverBackgroundService" /> walk it.
    /// </summary>
    public IReadOnlyCollection<Guid> CachedZoneIds =>
        [.. _signedZonesByZoneId.Keys.Union(_unsignableZoneIds.Keys)];

    /// <summary>All tracked zones, including transferred signatures and outstanding DS updates.</summary>
    internal IEnumerable<Guid> TrackedZoneIds =>
        CachedZoneIds
            .Union(_transferredSignedZonesByZoneId.Keys)
            .Union(_delegationDsStateByZoneId.Keys);

    /// <summary>
    ///     Reads the signed data committed on another node. A full refresh visits every parent
    ///     separately, so it only needs to record the child's current delegation keys.
    /// </summary>
    internal async Task ReloadPeerZoneAsync(
        Guid zoneId,
        bool fullRefresh,
        CancellationToken stoppingToken
    )
    {
        if (
            !await ReloadZoneCoreAsync(
                zoneId,
                stoppingToken,
                fullRefresh ? ReloadReason.Reconnect : ReloadReason.Peer
            )
        )
            throw new InvalidOperationException(
                $"Could not refresh signed data for zone '{zoneId}'."
            );
    }

    /// <summary>Distinguishes an originating change, a peer notification and a full reconciliation.</summary>
    private enum ReloadReason
    {
        Local,
        Peer,
        Reconnect,
    }

    /// <summary>
    ///     This method reloads one zone: it re-signs a Primary or CloudPrimary zone, or re-reads a
    ///     secondary's transferred DNSSEC records (as after a completed AXFR/IXFR). A zone that no
    ///     longer qualifies (deleted, disabled, another type, or not signed) is removed.
    ///     <para>
    ///         When the set of DS records the zone gives its parent changed (a KSK added, removed
    ///         or promoted, signing switched on or off, the zone renamed or deleted), the closest
    ///         parent hosted here is re-signed too (<see cref="LocalParentLocator" />), after
    ///         <see cref="IZoneUpdateService.BumpSerialForDnssecResignAsync" /> advances its SOA
    ///         serial, since its DS RRset is new content a secondary must transfer. For a rename
    ///         the parent of the old name is re-signed as well. The parent step succeeds only when
    ///         the bump and the signing both succeed. A failure is logged and does not fail this
    ///         reload, but the zone's DS state is then not stored, so the next reload of the zone
    ///         tries the parent again.
    ///     </para>
    /// </summary>
    /// <param name="zoneId">The identifier of the zone to reload.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    public async Task ReloadZoneAsync(Guid zoneId, CancellationToken stoppingToken = default) =>
        await ReloadZoneCoreAsync(zoneId, stoppingToken);

    /// <summary>
    ///     This method does the work of <see cref="ReloadZoneAsync" /> and reports whether
    ///     the zone data and affected parent data are current. Originating changes advance the
    ///     parent serial, while a peer reads the serial committed on the shared primary.
    /// </summary>
    private async Task<bool> ReloadZoneCoreAsync(
        Guid zoneId,
        CancellationToken stoppingToken,
        ReloadReason reason = ReloadReason.Local
    )
    {
        DelegationDsState pending = await ReloadSingleZoneAsync(
            zoneId,
            stoppingToken,
            publishCompletion: reason == ReloadReason.Local
        );

        if (pending is null)
            return false;

        _delegationDsStateByZoneId.TryGetValue(
            zoneId,
            out (DnsName Name, string Fingerprint) previous
        );
        string previousFingerprint = previous.Fingerprint ?? string.Empty;
        DnsName currentName = pending.Name ?? previous.Name;
        bool renamed = previous.Name is not null && currentName != previous.Name;
        bool changed =
            pending.Fingerprint != previousFingerprint
            || (renamed && (pending.Fingerprint.Length > 0 || previousFingerprint.Length > 0));

        bool parentsUpToDate = true;

        if (changed && zoneCache is not null && reason != ReloadReason.Reconnect)
        {
            try
            {
                HashSet<Guid> parentIds = [];

                // The old name's parent drops a DS that no longer has a zone behind it, and the
                // new name's parent gains one.
                foreach (DnsName name in new[] { previous.Name, currentName })
                    if (
                        name is not null
                        && LocalParentLocator.Find(zoneCache, name, zoneId).ParentZoneId
                            is Guid parentId
                    )
                        parentIds.Add(parentId);

                foreach (Guid parentId in parentIds)
                {
                    if (reason == ReloadReason.Peer)
                    {
                        // The originating node advances the parent serial. Read that serial and
                        // rebuild its signed DS set in memory on this node.
                        await zoneCache.ReloadZoneAsync(parentId, stoppingToken);
                        DelegationDsState parent = await ReloadSingleZoneAsync(
                            parentId,
                            stoppingToken,
                            publishCompletion: false
                        );
                        parentsUpToDate &= parent?.Reloaded == true;
                        continue;
                    }

                    parentsUpToDate &= await BumpSerialAndResignAsync(
                        parentId,
                        exception =>
                            logger.LogWarning(
                                exception,
                                "Could not bump the SOA serial of the parent zone '{ParentZoneId}' after the DS-relevant keys of zone '{ZoneId}' changed; it is retried at the next reload of that zone.",
                                parentId,
                                zoneId
                            ),
                        stoppingToken
                    );
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(
                    exception,
                    "Could not re-sign the parent of zone '{ZoneId}' after its DS-relevant keys changed; it is retried at the next reload of the zone.",
                    zoneId
                );
                parentsUpToDate = false;
            }
        }

        // Store the state only when the parent now serves the new DS set. Otherwise the next
        // reload of this zone sees the same change again and retries.
        if (parentsUpToDate)
            CommitDelegationDsState(zoneId, pending);

        return parentsUpToDate && pending.Reloaded;
    }

    /// <summary>
    ///     This method reloads one zone without touching any other, as
    ///     <see cref="ReloadZoneAsync" /> describes.
    /// </summary>
    /// <returns>
    ///     The state the zone's DS-relevant keys are in now, or <see langword="null" /> when
    ///     reading the keys failed (logged).
    /// </returns>
    private async Task<DelegationDsState> ReloadSingleZoneAsync(
        Guid zoneId,
        CancellationToken stoppingToken,
        bool publishCompletion
    )
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IZoneRepository zoneRepository =
            scope.ServiceProvider.GetRequiredService<IZoneRepository>();

        ZoneEntity zone = await zoneRepository.GetByIdAsync(zoneId, stoppingToken);
        bool reloaded = true;

        if (
            zone is
            {
                IsDisabled: false,
                Type: ZoneTypeEnum.Primary or ZoneTypeEnum.CloudPrimary,
                IsDnssecSigned: true,
            }
        )
        {
            // The zone's type may have changed, so drop any entry in the other dictionary.
            _transferredSignedZonesByZoneId.TryRemove(zoneId, out _);
            reloaded = await TrySignAndStoreAsync(
                zoneId,
                zone.Name,
                stoppingToken,
                publishCompletion
            );
        }
        else if (
            zone is not null
            && !zone.IsDisabled
            && IsTransferredSignedZoneType(zone.Type)
            && zone.IsDnssecSigned
        )
        {
            _signedZonesByZoneId.TryRemove(zoneId, out _);
            _unsignableZoneIds.TryRemove(zoneId, out _);
            reloaded = await TryLoadTransferredSignedDataAsync(
                zoneId,
                zone.Name,
                stoppingToken,
                clearMissing: !publishCompletion
            );
        }
        else
        {
            _signedZonesByZoneId.TryRemove(zoneId, out _);
            _unsignableZoneIds.TryRemove(zoneId, out _);
            _transferredSignedZonesByZoneId.TryRemove(zoneId, out _);
        }

        DelegationDsState state = await ComputeDelegationDsStateAsync(zone, stoppingToken);

        return state is null ? null : state with { Reloaded = reloaded };
    }

    /// <summary>
    ///     This method re-signs a zone whose signatures are close to expiring.
    ///     <see cref="DnssecResigningBackgroundService" /> calls it. New RRSIGs are a content change
    ///     secondaries must pick up, so it first bumps the SOA serial through
    ///     <see cref="IZoneUpdateService.BumpSerialForDnssecResignAsync" />. Re-signing after a
    ///     record change goes through <see cref="ReloadZoneAsync" /> instead, which does not bump
    ///     the serial because the change already did.
    /// </summary>
    /// <param name="zoneId">The identifier of the zone to re-sign.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    public async Task ResignForScheduledExpiryAsync(
        Guid zoneId,
        CancellationToken stoppingToken = default
    ) =>
        await BumpSerialAndResignAsync(
            zoneId,
            // The zone may have been deleted, disabled or unsigned since it was cached. The
            // reload still runs and removes it if so.
            exception =>
                logger.LogWarning(
                    exception,
                    "Could not bump the SOA serial while proactively re-signing zone '{ZoneId}'; re-checking its eligibility instead.",
                    zoneId
                ),
            stoppingToken
        );

    /// <summary>
    ///     This method advances a zone's SOA serial and then signs the zone, for the two causes
    ///     that change signed content without a record change: signatures close to expiry
    ///     (<see cref="ResignForScheduledExpiryAsync" />) and a new DS record set for a parent
    ///     (<see cref="ReloadZoneAsync" />). A failed bump is passed to
    ///     <paramref name="logBumpFailure" />, which logs the cause the caller knows; the zone is
    ///     still reloaded, which also drops a zone that no longer qualifies.
    ///     <para>
    ///         The zone is signed here and now, not left to the <see cref="DnsZoneChangedEvent" />
    ///         the bump publishes. That event is delivered later in the background, so until then
    ///         the new serial would be served with old signatures, and a signing failure would
    ///         reach no caller. The event still triggers a second sign of the same input. Skipping
    ///         it would also skip a real change that arrives in between, so the second sign stays.
    ///     </para>
    /// </summary>
    /// <param name="zoneId">The identifier of the zone to bump and sign.</param>
    /// <param name="logBumpFailure">Logs why the bump failed.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>
    ///     Whether the bump and the signing both succeeded. A storage failure while reloading is
    ///     thrown to the caller; the DS-change path catches it, the scheduled path lets it reach
    ///     the re-signing job.
    /// </returns>
    private async Task<bool> BumpSerialAndResignAsync(
        Guid zoneId,
        Action<Exception> logBumpFailure,
        CancellationToken stoppingToken
    )
    {
        bool bumped = true;

        await using (AsyncServiceScope scope = scopeFactory.CreateAsyncScope())
        {
            IZoneUpdateService zoneUpdateService =
                scope.ServiceProvider.GetRequiredService<IZoneUpdateService>();

            try
            {
                await zoneUpdateService.BumpSerialForDnssecResignAsync(zoneId, stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logBumpFailure(exception);
                bumped = false;
            }
        }

        return await ReloadZoneCoreAsync(zoneId, stoppingToken) && bumped;
    }

    /// <summary>
    ///     Signs one zone and caches the result. A local signing also publishes
    ///     <see cref="DnssecZoneResigningCompletedEvent" />. A failure (a storage error, for
    ///     example) is logged, not thrown, and the previous signed data is kept. When the signing
    ///     service returns <see langword="null" /> (no key can sign, or no key is left), the zone's signed data is
    ///     removed, the zone ID is kept in <see cref="_unsignableZoneIds" />, one Warning is
    ///     logged and no event is published.
    /// </summary>
    /// <returns>
    ///     <see langword="false" /> when signing failed and the previous data was kept. A zone
    ///     with no key that can sign counts as <see langword="true" />: that outcome is
    ///     deterministic and retrying cannot change it.
    /// </returns>
    private async Task<bool> TrySignAndStoreAsync(
        Guid zoneId,
        string zoneName,
        CancellationToken stoppingToken,
        bool publishCompletion = true
    )
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            IZoneSigningService signingService =
                scope.ServiceProvider.GetRequiredService<IZoneSigningService>();

            SignedZoneData signedData = await signingService.SignZoneAsync(zoneId, stoppingToken);

            if (signedData is null)
            {
                // Serve the zone unsigned: a DNSKEY RRset with no signatures would be bogus. The
                // ID stays listed so a later key change signs the zone again. The remedy for an
                // external parent is in the message because its DS cannot match any served key.
                _signedZonesByZoneId.TryRemove(zoneId, out _);
                _unsignableZoneIds[zoneId] = 0;
                logger.LogWarning(
                    "Zone '{ZoneName}' ({ZoneId}) is marked signed but has no key that can sign; it is served unsigned until a key with a permitted algorithm is added. If a parent zone published a DS record for it, replace or remove that DS.",
                    zoneName,
                    zoneId
                );
                return true;
            }

            _signedZonesByZoneId[zoneId] = signedData;
            _unsignableZoneIds.TryRemove(zoneId, out _);

            // A peer refresh only reconciles the local copy of the originator's change.
            if (publishCompletion)
                eventPublisher?.Publish(
                    new DnssecZoneResigningCompletedEvent(
                        DateTimeOffset.UtcNow,
                        zoneId,
                        zoneName,
                        signedData.SignatureExpiresAtUtc
                    )
                );

            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Failed to sign zone '{ZoneId}'.", zoneId);

            return false;
        }
    }

    /// <summary>
    ///     This record is the DS-relevant state of one zone: whether it gives its parent DS
    ///     records, its name (null for a zone that no longer exists), the key fingerprint and
    ///     whether the zone's own signing succeeded in this reload.
    /// </summary>
    private sealed record DelegationDsState(
        bool Contributes,
        DnsName Name,
        string Fingerprint,
        bool Reloaded = true
    );

    /// <summary>
    ///     This method reads the zone's current DS-relevant state: the
    ///     <see cref="DelegationDsKeys.Fingerprint" /> of its keys when it gives its parent DS
    ///     records (<see cref="DelegationDsKeys.ContributesDs" />, the rule the signer follows),
    ///     otherwise an empty one. It is one key query per reload of such a zone. It does not
    ///     store the state.
    /// </summary>
    /// <param name="zone">The zone, or <see langword="null" /> when it no longer exists.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>The state, or <see langword="null" /> when reading the keys failed (logged).</returns>
    private async Task<DelegationDsState> ComputeDelegationDsStateAsync(
        ZoneEntity zone,
        CancellationToken stoppingToken
    )
    {
        if (!DelegationDsKeys.ContributesDs(zone))
            return new DelegationDsState(false, zone is null ? null : DnsName.Parse(zone.Name), "");

        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            string fingerprint = DelegationDsKeys.Fingerprint(
                await scope
                    .ServiceProvider.GetRequiredService<IDnssecKeyRepository>()
                    .ListByZoneIdAsync(zone.Id, stoppingToken)
            );

            return new DelegationDsState(true, DnsName.Parse(zone.Name), fingerprint);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(
                exception,
                "Failed to read the DS-relevant keys of zone '{ZoneId}'; its parent is not re-signed.",
                zone.Id
            );

            return null;
        }
    }

    /// <summary>
    ///     This method stores a zone's state once its parent is up to date, or removes the entry
    ///     of a zone that no longer gives its parent DS records.
    /// </summary>
    private void CommitDelegationDsState(Guid zoneId, DelegationDsState state)
    {
        if (state is null)
            return;

        if (state.Contributes)
            _delegationDsStateByZoneId[zoneId] = (state.Name, state.Fingerprint);
        else
            _delegationDsStateByZoneId.TryRemove(zoneId, out _);
    }

    /// <summary>
    ///     This method reads a secondary zone's transferred DNSSEC records from storage, rebuilds
    ///     them with <see cref="TransferredSignedZoneDataBuilder" /> and caches the result: the
    ///     secondary counterpart of <see cref="TrySignAndStoreAsync" />. It never signs or uses a
    ///     key. Failures are logged, not thrown. It publishes no
    ///     <see cref="DnssecZoneResigningCompletedEvent" />, since this server did not sign the
    ///     zone.
    /// </summary>
    private async Task<bool> TryLoadTransferredSignedDataAsync(
        Guid zoneId,
        string zoneName,
        CancellationToken stoppingToken,
        bool clearMissing = false
    )
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            IRecordRepository recordRepository =
                scope.ServiceProvider.GetRequiredService<IRecordRepository>();

            IReadOnlyList<RecordEntity> storedRecords = await recordRepository.ListByZoneIdAsync(
                zoneId,
                stoppingToken
            );

            SignedZoneData signedData = TransferredSignedZoneDataBuilder.Build(
                DnsName.Parse(zoneName),
                storedRecords
            );

            if (signedData is not null)
                _transferredSignedZonesByZoneId[zoneId] = signedData;
            else if (clearMissing)
                // A peer can replace transferred content with unsigned records during a gap.
                _transferredSignedZonesByZoneId.TryRemove(zoneId, out _);

            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(
                exception,
                "Failed to load transferred DNSSEC content for zone '{ZoneId}'.",
                zoneId
            );
            return false;
        }
    }

    /// <summary>
    ///     This method reports whether a zone type's DNSSEC content is read from transferred
    ///     <see cref="RecordEntity" /> rows rather than signed here: the secondary types
    ///     <see cref="Cache.AuthoritativeZoneCache" /> answers from. CloudSecondary is included
    ///     although the cloud connectors import no DNSSEC record types (see
    ///     <c>CloudDnsRecordMapper</c>), so for it loading finds no DNSKEY and does nothing.
    /// </summary>
    private static bool IsTransferredSignedZoneType(ZoneTypeEnum zoneType) =>
        zoneType
            is ZoneTypeEnum.Secondary
                or ZoneTypeEnum.SecondaryCatalog
                or ZoneTypeEnum.CloudSecondary;
}
