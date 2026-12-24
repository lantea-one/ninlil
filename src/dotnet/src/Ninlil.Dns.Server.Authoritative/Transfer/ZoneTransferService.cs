using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Dnssec;
using Ninlil.Dns.Server.Authoritative.Options;
using Ninlil.Dns.Server.Authoritative.Refresh;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Tsig;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Transfer;

/// <summary>
///     This class implements <see cref="IZoneTransferService" />. It serves AXFR and IXFR from
///     <see cref="AuthoritativeZoneCache" /> and the change journal
///     (<see cref="IZoneChangeJournalRepository" />), after checking transport, TSIG and zone
///     name. For a signed zone it adds the DNSKEY, RRSIG, NSEC or NSEC3, NSEC3PARAM and generated
///     DS records from <see cref="SignedZoneCache" />; nothing is signed here. Records marked
///     <c>ExcludeFromSync</c> are left out. Every response message is TSIG-signed, chained as RFC
///     8945 §5.3.1 describes. Every AXFR, and every IXFR answer longer than the single "current"
///     SOA, ends with the zone's SOA (RFC 5936 §2.2, RFC 1995 §4), so a pull client
///     (<see cref="ZoneTransferResponseAssembler" />) knows the transfer is complete without
///     waiting for the connection to close. An incremental IXFR answer opens each difference
///     sequence with the SOA the step replaced and the SOA it wrote, as the journal recorded them
///     (<see cref="ZoneChangeJournalEntryEntity.OldSoaRecordJson" />); a window whose history is
///     missing or inconsistent gets a full transfer. A stored record whose data cannot be written
///     as RDATA is not in the cache (<see cref="CachedZone" /> leaves it out and logs it), so it is
///     absent from every transfer, as it is from the signed content. A zone whose SOA cannot be
///     written gets a signed SERVFAIL, because no transfer can start or end without it.
/// </summary>
/// <param name="zoneCache">The cache this service transfers zones out of.</param>
/// <param name="signedZoneCache">
///     The cache the DNSSEC records of signed zones are read from.
/// </param>
/// <param name="journalRepository">The repository IXFR's incremental diffs are read from.</param>
/// <param name="tsigService">The service used to verify the request and sign each response.</param>
/// <param name="options">
///     The records-per-message setting, read through <see cref="IOptionsMonitor{TOptions}" /> on
///     every transfer.
/// </param>
/// <param name="expiryTracker">
///     Which secondary zones have expired (RFC 1034 §4.3.5); a transfer of one gets a signed
///     SERVFAIL, so a downstream secondary does not copy an expired zone. <see langword="null" />
///     means no zone expires.
/// </param>
/// <param name="logger">
///     The logger that reports an unwritable SOA and a journal that cannot be sent incrementally.
///     <see langword="null" /> logs nothing.
/// </param>
public class ZoneTransferService(
    AuthoritativeZoneCache zoneCache,
    SignedZoneCache signedZoneCache,
    IZoneChangeJournalRepository journalRepository,
    ITsigService tsigService,
    IOptionsMonitor<ZoneTransferOptions> options,
    SecondaryZoneExpiryTracker expiryTracker = null,
    ILogger<ZoneTransferService> logger = null
) : IZoneTransferService
{
    /// <inheritdoc />
    public async IAsyncEnumerable<DnsMessage> CreateAxfrResponseAsync(
        DnsQueryContext context,
        [EnumeratorCancellation] CancellationToken stoppingToken = default
    )
    {
        DnsMessage request = context.Request;

        if (request.Questions.Count == 0)
        {
            yield return ErrorResponse(request, DnsResponseCodeEnum.FormatError);
            yield break;
        }

        DnsQuestion question = request.Questions[0];
        (CachedZone zone, TsigVerificationResult tsigResult, DnsMessage authorizationError) =
            await AuthorizeAsync(request, context, question, stoppingToken);

        if (authorizationError is not null)
        {
            yield return authorizationError;
            yield break;
        }

        IReadOnlyList<RecordEntity> soaRecords = zone.GetRecords(
            zone.ApexName,
            DnsResourceRecordTypeEnum.Soa
        );

        if (soaRecords.Count == 0)
        {
            // A zone without an SOA cannot be transferred (RFC 5936 needs it at both ends); this
            // should not happen.
            yield return await SignedErrorResponseAsync(
                request,
                DnsResponseCodeEnum.ServerFailure,
                tsigResult.Key.Name,
                stoppingToken
            );
            yield break;
        }

        if (!TryWriteSoa(soaRecords[0], zone, out DnsResourceRecord soaWireRecord))
        {
            yield return await SignedErrorResponseAsync(
                request,
                DnsResponseCodeEnum.ServerFailure,
                tsigResult.Key.Name,
                stoppingToken
            );
            yield break;
        }

        List<DnsResourceRecord> otherRecords =
        [
            .. zone.GetAllRecords()
                .Where(record =>
                    record.Type != DnsResourceRecordTypeEnum.Soa
                    && !record.ExcludeFromSync
                    && !record.HasAnswerPolicy()
                )
                .Select(record =>
                    RecordEntityCodec.ToWireRecord(record, DnsName.Parse(record.Name))
                ),
        ];

        // DNSSEC records are not in AuthoritativeZoneCache, so add them from SignedZoneCache or
        // the secondary would get only unsigned data.
        if (
            zone.Zone.IsDnssecSigned
            && signedZoneCache.GetSignedData(zone.Zone.Id) is { } signedData
        )
            otherRecords.AddRange(FlattenSignedZoneContent(signedData));

        // An RRset holds no duplicate records (RFC 2181 §5). A signed secondary's cache already
        // holds the transferred DNSSEC rows, and a stored DS is also in the signed content, so
        // the first occurrence of each (owner, type, class, RDATA) is kept.
        otherRecords = DeduplicateRecords(otherRecords);

        List<List<DnsResourceRecord>> chunks = Chunk(
            otherRecords,
            Math.Max(1, options.CurrentValue.RecordsPerMessage)
        );

        if (chunks.Count == 0)
            chunks.Add([]);

        chunks[0].Insert(0, soaWireRecord);

        // RFC 5936 §2.2: every AXFR ends with the SOA, however many messages it spans. A pull
        // client ends the transfer there instead of waiting for the connection to close.
        chunks[^1].Add(soaWireRecord);

        // RFC 8945 §5.3.1: the first message chains from the request MAC and each later one from
        // the previous message's MAC. Every message is signed, so no unsigned bytes are ever added.
        byte[] priorMac = null;

        foreach (List<DnsResourceRecord> chunk in chunks)
        {
            stoppingToken.ThrowIfCancellationRequested();

            DnsMessage signed = await SignSequenceMessageAsync(
                BuildMessage(request, question, chunk),
                tsigResult.Key.Name,
                request.Id,
                request.Tsig.Mac,
                priorMac,
                stoppingToken
            );
            priorMac = signed.Tsig.Mac;

            yield return signed;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<DnsMessage> CreateIxfrResponseAsync(
        DnsQueryContext context,
        [EnumeratorCancellation] CancellationToken stoppingToken = default
    )
    {
        DnsMessage request = context.Request;

        if (request.Questions.Count == 0)
        {
            yield return ErrorResponse(request, DnsResponseCodeEnum.FormatError);
            yield break;
        }

        DnsQuestion question = request.Questions[0];
        (CachedZone zone, TsigVerificationResult tsigResult, DnsMessage authorizationError) =
            await AuthorizeAsync(request, context, question, stoppingToken);

        if (authorizationError is not null)
        {
            yield return authorizationError;
            yield break;
        }

        // RFC 1995 §3: the client's serial arrives as an SOA in the Authority section.
        DnsResourceRecord clientSoaWireRecord = request.AuthorityRecords.FirstOrDefault(record =>
            record.Type == DnsResourceRecordTypeEnum.Soa
        );

        if (
            clientSoaWireRecord is null
            || DnsRecordDataCodecRegistry.Decode(
                DnsResourceRecordTypeEnum.Soa,
                clientSoaWireRecord.Data
            )
                is not SoaRecordData clientSoaData
        )
        {
            yield return await SignedErrorResponseAsync(
                request,
                DnsResponseCodeEnum.FormatError,
                tsigResult.Key.Name,
                stoppingToken
            );
            yield break;
        }

        IReadOnlyList<RecordEntity> currentSoaRecords = zone.GetRecords(
            zone.ApexName,
            DnsResourceRecordTypeEnum.Soa
        );

        // TryWriteSoa runs before the decode: it catches a row that cannot be read or written, so
        // the decode below sees only a readable one.
        DnsResourceRecord currentSoaWireRecord = null;
        RecordEntity currentSoaRecord = currentSoaRecords.Count > 0 ? currentSoaRecords[0] : null;

        if (
            currentSoaRecord is null
            || !TryWriteSoa(currentSoaRecord, zone, out currentSoaWireRecord)
            || RecordEntityCodec.DecodeTypedData(currentSoaRecord)
                is not SoaRecordData currentSoaData
        )
        {
            yield return await SignedErrorResponseAsync(
                request,
                DnsResponseCodeEnum.ServerFailure,
                tsigResult.Key.Name,
                stoppingToken
            );
            yield break;
        }

        long clientSerial = clientSoaData.Serial;
        long serverSerial = currentSoaData.Serial;

        if (!SoaSerialArithmetic.IsGreaterThan(currentSoaData.Serial, clientSoaData.Serial))
        {
            // The client is current, claims a newer serial, or is exactly 2^31 away (undefined in
            // RFC 1982 §3.2, treated as not newer): answer with the current SOA alone, a
            // single-message answer signed from the request MAC.
            yield return await tsigService.SignResponseAsync(
                BuildMessage(request, question, [currentSoaWireRecord]),
                tsigResult.Key.Name,
                request.Id,
                request.Tsig.Mac,
                stoppingToken
            );
            yield break;
        }

        // Read the signed content once; it decides whether IXFR can be incremental and is added to
        // a full answer.
        SignedZoneData signedData = zone.Zone.IsDnssecSigned
            ? signedZoneCache.GetSignedData(zone.Zone.Id)
            : null;

        // A signed zone never gets an incremental answer, so skip the journal.
        IReadOnlyList<ZoneChangeJournalEntryEntity> journalEntries = signedData is null
            ? await journalRepository.ListSinceSerialAsync(
                zone.Zone.Id,
                clientSerial,
                stoppingToken
            )
            : [];

        // The journal orders and filters by the raw serial, so a chain that crosses a serial wrap is
        // never found and the answer falls back to a full transfer, which RFC 1995 §4 allows.
        // Signed zones always get a full transfer: every signing pass recomputes all RRSIGs, so no
        // signed diff is journaled. Otherwise the journal must cover the client's serial to the
        // current one without gaps, and every step must carry the SOA it replaced and the SOA it
        // wrote, ending at the current SOA.
        List<DnsResourceRecord> recordSequence = [currentSoaWireRecord];

        if (
            signedData is null
            && TryBuildIncrementalSequence(
                journalEntries,
                zone,
                currentSoaRecord,
                clientSerial,
                serverSerial,
                out List<DnsResourceRecord> incrementalRecords
            )
        )
        {
            recordSequence.AddRange(incrementalRecords);
        }
        else
        {
            // No usable history (too old, not journaled, or a gap): send a full transfer. The client
            // recognizes it because the record after the first SOA is not an older SOA.
            List<DnsResourceRecord> fullRecords =
            [
                .. zone.GetAllRecords()
                    .Where(record =>
                        record.Type != DnsResourceRecordTypeEnum.Soa
                        && !record.ExcludeFromSync
                        && !record.HasAnswerPolicy()
                    )
                    .Select(record =>
                        RecordEntityCodec.ToWireRecord(record, DnsName.Parse(record.Name))
                    ),
            ];

            // Only this branch runs for a signed zone, so the signed records join a full answer
            // here.
            if (signedData is not null)
                fullRecords.AddRange(FlattenSignedZoneContent(signedData));

            // An RRset holds no duplicate records (RFC 2181 §5). A signed secondary's cache already
            // holds the transferred DNSSEC rows, so repeats are dropped as in the AXFR answer. The
            // incremental branch is not deduplicated: SOAs and records legitimately repeat across
            // steps.
            recordSequence.AddRange(DeduplicateRecords(fullRecords));
        }

        List<List<DnsResourceRecord>> chunks = Chunk(
            recordSequence,
            Math.Max(1, options.CurrentValue.RecordsPerMessage)
        );

        // RFC 1995 §4: an incremental or full answer ends with the current SOA, in one message
        // or many. The sequence always holds the leading SOA, so there is at least one chunk.
        chunks[^1].Add(currentSoaWireRecord);

        // Chained as in CreateAxfrResponseAsync.
        byte[] priorMac = null;

        foreach (List<DnsResourceRecord> chunk in chunks)
        {
            stoppingToken.ThrowIfCancellationRequested();

            DnsMessage signed = await SignSequenceMessageAsync(
                BuildMessage(request, question, chunk),
                tsigResult.Key.Name,
                request.Id,
                request.Tsig.Mac,
                priorMac,
                stoppingToken
            );
            priorMac = signed.Tsig.Mac;

            yield return signed;
        }
    }

    /// <summary>
    ///     This method signs one message of an answer sequence (RFC 8945 §5.3.1): the first
    ///     (<paramref name="priorMac" /> is <see langword="null" />) with
    ///     <see cref="ITsigService.SignResponseAsync" /> from the request MAC, later ones with
    ///     <see cref="ITsigService.SignContinuationAsync" /> from the previous message's MAC.
    /// </summary>
    private Task<DnsMessage> SignSequenceMessageAsync(
        DnsMessage message,
        string keyName,
        ushort originalId,
        byte[] requestMac,
        byte[] priorMac,
        CancellationToken stoppingToken
    ) =>
        priorMac is null
            ? tsigService.SignResponseAsync(message, keyName, originalId, requestMac, stoppingToken)
            : tsigService.SignContinuationAsync(
                message,
                keyName,
                originalId,
                priorMac,
                stoppingToken
            );

    /// <summary>
    ///     This method runs the checks AXFR and IXFR share: the request came over TCP, TLS or QUIC,
    ///     carries a TSIG that verifies, names a hosted zone's apex, uses a key listed in the
    ///     zone's <see cref="ZoneEntity.TransferTsigKeyNames" /> and names a zone that has not
    ///     expired.
    /// </summary>
    /// <returns>
    ///     On success, the zone and TSIG result with a <see langword="null" /> error; on failure,
    ///     <see langword="null" /> zone and result and the one message to yield.
    /// </returns>
    private async Task<(
        CachedZone Zone,
        TsigVerificationResult TsigResult,
        DnsMessage Error
    )> AuthorizeAsync(
        DnsMessage request,
        DnsQueryContext context,
        DnsQuestion question,
        CancellationToken stoppingToken
    )
    {
        // RFC 5936 §4.2 limits AXFR to TCP. IXFR is limited too, so its UDP truncate-and-retry
        // (RFC 1995 §2) need not be implemented. TLS (RFC 9103) and QUIC are stream transports
        // and are accepted; only UDP is refused.
        if (
            context.Protocol
            is not (
                DnsTransportProtocolEnum.Tcp
                or DnsTransportProtocolEnum.Tls
                or DnsTransportProtocolEnum.Quic
            )
        )
            return (null, null, ErrorResponse(request, DnsResponseCodeEnum.Refused));

        // Zone transfers always require TSIG; there is no address-based allowance. A request
        // without a signature gets a plain REFUSED: there is no key to sign with.
        if (request.Tsig is null)
            return (null, null, ErrorResponse(request, DnsResponseCodeEnum.Refused));

        // Stream transfers bypass the query pipeline (ZoneTransferRequestRunner), so its
        // transaction-signature gate has not run and this is the only verification.
        TsigVerificationResult tsigResult = await tsigService.VerifyAsync(
            context.RawMessage,
            context.TsigRecordStartOffset,
            request,
            stoppingToken
        );

        if (!tsigResult.IsValid)
            return (
                null,
                null,
                await tsigService.SignErrorResponseAsync(
                    ErrorResponse(request, DnsResponseCodeEnum.NotAuthoritative),
                    request.Tsig,
                    tsigResult,
                    stoppingToken
                )
            );

        // A transfer must name the zone apex, not a name inside the zone.
        CachedZone zone = zoneCache.FindZone(question.Name);

        if (
            zone is null
            || zone.ApexName != question.Name
            // The key must also be bound to this zone (ZoneEntity.TransferTsigKeyNames); an empty
            // list accepts no key. Both refusals are signed, since the signature verified.
            || !ZoneTsigKeyBinding.IsAllowed(zone.Zone.TransferTsigKeyNames, tsigResult.Key.Name)
        )
            return (
                null,
                null,
                await SignedErrorResponseAsync(
                    request,
                    DnsResponseCodeEnum.Refused,
                    tsigResult.Key.Name,
                    stoppingToken
                )
            );

        // An expired secondary must not feed a downstream secondary. The refusal is signed, since
        // the request verified, and only a key bound to the zone learns the state.
        if (expiryTracker?.IsExpired(zone.Zone.Id) == true)
            return (
                null,
                null,
                await SignedErrorResponseAsync(
                    request,
                    DnsResponseCodeEnum.ServerFailure,
                    tsigResult.Key.Name,
                    stoppingToken
                )
            );

        return (zone, tsigResult, null);
    }

    /// <summary>
    ///     This method builds an error reply to a request whose TSIG verified and signs it from
    ///     the request MAC (RFC 8945 §5.3), so the client can tell the reply came from the primary.
    /// </summary>
    private async Task<DnsMessage> SignedErrorResponseAsync(
        DnsMessage request,
        DnsResponseCodeEnum responseCode,
        string keyName,
        CancellationToken stoppingToken
    ) =>
        await tsigService.SignResponseAsync(
            ErrorResponse(request, responseCode),
            keyName,
            request.Id,
            request.Tsig.Mac,
            stoppingToken
        );

    /// <summary>
    ///     This method builds one message in a transfer response sequence.
    /// </summary>
    private static DnsMessage BuildMessage(
        DnsMessage request,
        DnsQuestion question,
        IReadOnlyList<DnsResourceRecord> records
    ) =>
        new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            IsAuthoritativeAnswer = true,
            ResponseCode = DnsResponseCodeEnum.NoError,
            Questions = { question },
            Answers = [.. records],
        };

    /// <summary>
    ///     This method builds the unsigned reply to a rejected transfer, echoing the question. The
    ///     caller signs it when the request's TSIG verified (<see cref="SignedErrorResponseAsync" />)
    ///     and leaves it unsigned or error-marked otherwise (RFC 8945 §5.3.2).
    /// </summary>
    private static DnsMessage ErrorResponse(DnsMessage request, DnsResponseCodeEnum responseCode) =>
        new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            ResponseCode = responseCode,
            Questions = [.. request.Questions],
        };

    /// <summary>
    ///     This method reads the SOA history of journal entries for an incremental answer: the SOA
    ///     each step replaced and the SOA it wrote, as wire records owned by the zone apex. It
    ///     succeeds only when every entry holds both snapshots, each decodes as an SOA whose serial
    ///     is the entry's serial, each entry's old SOA equals the previous entry's new SOA, and the
    ///     last new SOA equals the current SOA (data and TTL). Any other history is incomplete or
    ///     inconsistent, and the caller answers with a full transfer instead (RFC 1995 §4 allows
    ///     that).
    /// </summary>
    /// <param name="entries">The journal entries of the window, oldest first.</param>
    /// <param name="apexName">The zone apex, the owner of every returned SOA.</param>
    /// <param name="currentSoaRecord">The zone's stored SOA.</param>
    /// <param name="history">On success, one pair per entry; otherwise <see langword="null" />.</param>
    private static bool TryBuildSoaHistory(
        IReadOnlyList<ZoneChangeJournalEntryEntity> entries,
        DnsName apexName,
        RecordEntity currentSoaRecord,
        out List<(DnsResourceRecord OldSoa, DnsResourceRecord NewSoa)> history
    )
    {
        history = null;
        List<(DnsResourceRecord OldSoa, DnsResourceRecord NewSoa)> result = [];
        RecordEntity previousNew = null;

        foreach (ZoneChangeJournalEntryEntity entry in entries)
        {
            if (
                !TryReadSoaSnapshot(
                    entry.OldSoaRecordJson,
                    apexName,
                    entry.OldSerial,
                    out RecordEntity oldSoa
                )
                || !TryReadSoaSnapshot(
                    entry.NewSoaRecordJson,
                    apexName,
                    entry.NewSerial,
                    out RecordEntity newSoa
                )
                || (previousNew is not null && !IsSameSoa(previousNew, oldSoa))
            )
                return false;

            result.Add(
                (
                    RecordEntityCodec.ToWireRecord(oldSoa, apexName),
                    RecordEntityCodec.ToWireRecord(newSoa, apexName)
                )
            );
            previousNew = newSoa;
        }

        // A write that bypassed ZoneUpdateService leaves the last recorded SOA different from the
        // stored one; the history cannot be trusted then.
        if (previousNew is null || !IsSameSoa(previousNew, currentSoaRecord))
            return false;

        history = result;
        return true;
    }

    /// <summary>
    ///     This method decodes one stored SOA snapshot and checks it is an SOA at the apex with the
    ///     expected serial.
    /// </summary>
    private static bool TryReadSoaSnapshot(
        string json,
        DnsName apexName,
        long expectedSerial,
        out RecordEntity snapshot
    )
    {
        snapshot = null;

        if (string.IsNullOrEmpty(json))
            return false;

        RecordEntity decoded = Ninlil.Common.Serializer.JsonSerializer.Deserialize<RecordEntity>(
            json
        );

        if (
            decoded is null
            || decoded.Type != DnsResourceRecordTypeEnum.Soa
            || DnsName.Parse(decoded.Name) != apexName
            || RecordEntityCodec.DecodeTypedData(decoded) is not SoaRecordData data
            || data.Serial != expectedSerial
        )
            return false;

        snapshot = decoded;
        return true;
    }

    /// <summary>
    ///     This method tells whether two SOA records carry the same owner, TTL and data.
    /// </summary>
    private static bool IsSameSoa(RecordEntity first, RecordEntity second) =>
        first.TimeToLiveSeconds == second.TimeToLiveSeconds
        && DnsName.Parse(first.Name) == DnsName.Parse(second.Name)
        && Equals(
            RecordEntityCodec.DecodeTypedData(first),
            RecordEntityCodec.DecodeTypedData(second)
        );

    /// <summary>
    ///     This method builds the difference sequences of an incremental IXFR answer from the
    ///     journal, without the leading and closing current SOA.
    ///     <para>
    ///         A snapshot in the journal that cannot be read or written as RDATA does not fail the
    ///         transfer: the method logs a Warning and returns <see langword="false" />, and the
    ///         caller sends a full transfer, which RFC 1995 §4 allows. Leaving the record out of
    ///         one step instead would give the client a diff that deletes or adds a record the full
    ///         view never had.
    ///     </para>
    /// </summary>
    /// <param name="journalEntries">The journal entries since the client's serial, oldest first.</param>
    /// <param name="zone">The cached zone.</param>
    /// <param name="currentSoaRecord">The zone's stored SOA.</param>
    /// <param name="clientSerial">The serial the client holds.</param>
    /// <param name="serverSerial">The zone's current serial.</param>
    /// <param name="records">On success, the sequences; otherwise <see langword="null" />.</param>
    /// <returns>Whether the journal covers the range and every snapshot was usable.</returns>
    private bool TryBuildIncrementalSequence(
        IReadOnlyList<ZoneChangeJournalEntryEntity> journalEntries,
        CachedZone zone,
        RecordEntity currentSoaRecord,
        long clientSerial,
        long serverSerial,
        out List<DnsResourceRecord> records
    )
    {
        records = null;

        if (
            journalEntries.Count == 0
            || journalEntries[0].OldSerial != clientSerial
            || journalEntries[^1].NewSerial != serverSerial
            || !IsContiguousChain(journalEntries)
        )
            return false;

        try
        {
            if (
                !TryBuildSoaHistory(
                    journalEntries,
                    zone.ApexName,
                    currentSoaRecord,
                    out List<(DnsResourceRecord OldSoa, DnsResourceRecord NewSoa)> soaHistory
                )
            )
                return false;

            List<DnsResourceRecord> sequence = [];

            for (int i = 0; i < journalEntries.Count; i++)
            {
                ZoneChangeJournalEntryEntity entry = journalEntries[i];

                List<DnsResourceRecord> removed = DecodeRecordSnapshot(
                    entry.RemovedRecordsJson,
                    out _
                );
                List<DnsResourceRecord> added = DecodeRecordSnapshot(
                    entry.AddedRecordsJson,
                    out bool hasPolicy
                );
                // Two public rows can share one wire address. Use a full transfer (RFC 1995 §4)
                // when the row-level deletion would withdraw an address that still exists.
                if (hasPolicy && removed.Any(old => StillPublished(zone, old)))
                    return false;

                // RFC 1995 §4: each difference sequence opens with the SOA it replaces, then the
                // deleted records, then the SOA it creates, then the added records.
                sequence.Add(soaHistory[i].OldSoa);
                sequence.AddRange(removed);
                sequence.Add(soaHistory[i].NewSoa);
                sequence.AddRange(added);
            }

            records = sequence;
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The exception is logged whole: the catch also covers SOA history and JSON
            // decoding, so a fault other than unwritable RDATA must stay traceable.
            logger?.LogWarning(
                exception,
                "Zone {Zone}: the change journal cannot be sent as an incremental transfer ({Reason}); a full transfer is sent instead.",
                zone.Zone.Name,
                exception.Message
            );
            return false;
        }
    }

    /// <summary>
    ///     This method writes the zone's SOA record as RDATA, for a transfer to start and end
    ///     with. The apex SOA is never left out of the cache even when its data is unwritable,
    ///     because the zone cannot be served without it; the transfer fails instead.
    /// </summary>
    /// <param name="soaRecord">The stored SOA.</param>
    /// <param name="zone">The cached zone, for the owner name and the Warning.</param>
    /// <param name="wire">On success, the SOA in wire form; otherwise <see langword="null" />.</param>
    /// <returns><see langword="false" /> after logging a Warning if the SOA cannot be written.</returns>
    private bool TryWriteSoa(RecordEntity soaRecord, CachedZone zone, out DnsResourceRecord wire)
    {
        wire = null;

        try
        {
            wire = RecordEntityCodec.ToWireRecord(soaRecord, zone.ApexName);

            if (wire is null)
            {
                logger?.LogWarning(
                    "Zone {Zone}: the SOA record ({RecordId}) cannot be written as RDATA (no RDATA codec for the type); the transfer is refused with SERVFAIL.",
                    zone.Zone.Name,
                    soaRecord.Id
                );
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger?.LogWarning(
                "Zone {Zone}: the SOA record ({RecordId}) cannot be written as RDATA ({Reason}); the transfer is refused with SERVFAIL.",
                zone.Zone.Name,
                soaRecord.Id,
                exception.Message
            );
            return false;
        }
    }

    private static bool StillPublished(CachedZone zone, DnsResourceRecord old) =>
        zone.GetRecords(old.Name, old.Type)
            .Any(row =>
                !row.ExcludeFromSync
                && row.Class == old.Class
                && RecordEntityCodec.ToWireRecord(row, old.Name) is { } wire
                && wire.Data.AsSpan().SequenceEqual(old.Data)
            );

    /// <summary>Projects one side of a journal step to the public transfer view.</summary>
    private static List<DnsResourceRecord> DecodeRecordSnapshot(string json, out bool hasPolicy)
    {
        List<RecordEntity> rows =
            Ninlil.Common.Serializer.JsonSerializer.Deserialize<List<RecordEntity>>(json) ?? [];
        List<DnsResourceRecord> records = [];
        hasPolicy = false;
        foreach (RecordEntity row in rows)
        {
            if (row.HasAnswerPolicy())
            {
                hasPolicy = true;
                continue;
            }
            if (
                !row.ExcludeFromSync
                && !row.IsDisabled
                && RecordEntityCodec.ToWireRecord(row, DnsName.Parse(row.Name)) is { } wire
            )
                records.Add(wire);
        }
        return records;
    }

    /// <summary>
    ///     This method checks that journal entries form an unbroken chain, each old serial equal to
    ///     the previous new serial, with no gap from a pruned entry.
    /// </summary>
    private static bool IsContiguousChain(IReadOnlyList<ZoneChangeJournalEntryEntity> entries)
    {
        for (int i = 1; i < entries.Count; i++)
            if (entries[i].OldSerial != entries[i - 1].NewSerial)
                return false;

        return true;
    }

    /// <summary>
    ///     This method lists a zone's signed content from <see cref="SignedZoneCache" /> for a full
    ///     transfer: the DNSKEY records, the NSEC or NSEC3 chain and NSEC3PARAM, the DS records of
    ///     the delegations, and the RRSIGs over all of them. The caller removes records that the
    ///     zone cache already holds as ordinary rows.
    /// </summary>
    private static List<DnsResourceRecord> FlattenSignedZoneContent(SignedZoneData signedData)
    {
        List<DnsResourceRecord> records =
        [
            .. signedData.DnsKeyRecords,
            .. signedData.DenialOfExistenceRecords,
        ];

        if (signedData.Nsec3ParamRecord is not null)
            records.Add(signedData.Nsec3ParamRecord);

        foreach (
            IReadOnlyList<DnsResourceRecord> dsRecords in signedData
                .DsRecordsByDelegationName
                .Values
        )
            records.AddRange(dsRecords);

        foreach (IReadOnlyList<DnsResourceRecord> rrsigs in signedData.RrsigsByCoveredRrset.Values)
            records.AddRange(rrsigs);

        return records;
    }

    /// <summary>
    ///     This method removes repeated records from a transfer's record list, keeping the first
    ///     occurrence and the original order. Records are equal when owner, type, class and RDATA
    ///     match; the TTL is not compared, since an RRset has one TTL (RFC 2181 §5.2).
    /// </summary>
    private static List<DnsResourceRecord> DeduplicateRecords(
        IReadOnlyList<DnsResourceRecord> records
    )
    {
        HashSet<(
            DnsName Name,
            DnsResourceRecordTypeEnum Type,
            DnsClassEnum Class,
            string Data
        )> seen = [];
        List<DnsResourceRecord> result = [];

        foreach (DnsResourceRecord record in records)
            if (
                seen.Add((record.Name, record.Type, record.Class, Convert.ToHexString(record.Data)))
            )
                result.Add(record);

        return result;
    }

    /// <summary>
    ///     This method splits a list into fixed-size chunks, the last of which may be smaller.
    /// </summary>
    private static List<List<T>> Chunk<T>(IReadOnlyList<T> items, int size)
    {
        List<List<T>> chunks = [];

        for (int i = 0; i < items.Count; i += size)
            chunks.Add([.. items.Skip(i).Take(size)]);

        return chunks;
    }
}
