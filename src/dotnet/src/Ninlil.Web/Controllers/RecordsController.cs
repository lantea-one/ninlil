using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Web.Examples.Records;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Routing;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     This controller manages the records of one zone, nested under it at
///     <c>/api/zones/{zoneId}/records</c>. Every content change goes through
///     <see cref="IZoneUpdateService" />, the single path for changing zone content, so the SOA
///     serial, the transfer journal, the cache reload and, for a signed zone, re-signing are
///     handled there. Reads need <c>zones:read</c> and changes need <c>zones:write</c>, as for
///     <see cref="ZonesController" />.
///     <para>
///         <see cref="IZoneUpdateService" /> is shared with the DNS-protocol write paths (RFC 2136
///         dynamic update, AXFR/IXFR pulls, cloud DNS sync, CAA and PTR management, and the ACME
///         DNS-01 responder), so it reports failures as <see cref="InvalidOperationException" />
///         rather than the REST exception types. This controller catches that exception at its
///         boundary and maps it with <see cref="TranslateZoneUpdateFailure" />.
///     </para>
/// </summary>
/// <param name="zoneRepository">Confirms the zone exists.</param>
/// <param name="recordRepository">Reads records.</param>
/// <param name="zoneUpdateService">Applies every change to record content.</param>
/// <param name="clientGroupRepository">Validates explicit assignments to client groups.</param>
/// <param name="scopeFactory">Isolates the validation reads from the journal's write scope.</param>
[ApiController]
[Route("api/zones/{zoneId:guid}/records")]
public class RecordsController(
    IZoneRepository zoneRepository,
    IRecordRepository recordRepository,
    IZoneUpdateService zoneUpdateService,
    IDnsClientGroupRepository clientGroupRepository,
    IServiceScopeFactory scopeFactory
) : ControllerBase
{
    /// <summary>
    ///     This action lists a zone's records, one page at a time, with their data as structured
    ///     camelCase JSON. Returns 404 for an unknown zone. Requires <c>zones:read</c>.
    /// </summary>
    [HttpGet]
    [ReadFromReplica]
    [RequirePermission("zones:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(RecordDetailPagedResultExample))]
    public async Task<ActionResult<PagedResult<RecordDetail>>> List(
        Guid zoneId,
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    )
    {
        if (await zoneRepository.GetByIdAsync(zoneId, stoppingToken) is null)
            throw new NotFoundException("Zone", zoneId.ToString());

        (int skip, int take) = (pagination ?? new PaginationQuery()).Normalize();

        // The page and the total count are both computed by the storage engine for this zone
        // (ORDER BY/OFFSET/LIMIT or the MongoDB equivalent), not by loading the whole zone into
        // memory.
        IReadOnlyList<RecordEntity> records = await recordRepository.SearchByZoneIdAsync(
            zoneId,
            skip,
            take,
            stoppingToken
        );
        int totalCount = await recordRepository.CountByZoneIdAsync(zoneId, stoppingToken);

        return Ok(
            new PagedResult<RecordDetail>([.. records.Select(ToDetail)], skip, take, totalCount)
        );
    }

    /// <summary>
    ///     This action returns one record. Returns 404 when the record does not exist or belongs to
    ///     another zone. Requires <c>zones:read</c>.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ReadFromReplica]
    [RequirePermission("zones:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(RecordDetailExample))]
    public async Task<ActionResult<RecordDetail>> Get(
        Guid zoneId,
        Guid id,
        CancellationToken stoppingToken
    )
    {
        RecordEntity record = await recordRepository.GetByIdAsync(id, stoppingToken);
        if (record is null || record.ZoneId != zoneId)
            throw new NotFoundException("Record", id.ToString());

        return Ok(ToDetail(record));
    }

    /// <summary>
    ///     This action adds a record to the zone. A zone's first record must be its SOA, since
    ///     without it there is no serial to advance; that first record bootstraps the zone, and later
    ///     records go through the same change path as DNS dynamic updates. Returns 400 when the first record
    ///     is not an SOA, is an SOA that is not at the zone's own name, the name is not a valid DNS
    ///     name or is neither the zone's name nor below it, or the data does not fit the record
    ///     type (an APL item must be in canonical form, RFC 3123 §4), 404 for an unknown zone, and
    ///     409 for a second SOA or a zone that has records but no SOA at its apex. The
    ///     owner name "@" means the zone's own name (RFC 1035 §5.1) and is stored as that name.
    ///     Records created here are static and do not expire through scavenging.
    ///     Requires <c>zones:write</c>.
    /// </summary>
    [HttpPost]
    [RequirePermission("zones:write")]
    [SwaggerRequestExample(typeof(RecordWriteRequest), typeof(RecordWriteRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status201Created, typeof(RecordDetailExample))]
    public async Task<ActionResult<RecordDetail>> Create(
        Guid zoneId,
        RecordWriteRequest request,
        CancellationToken stoppingToken
    )
    {
        // The journal must read fresh zone settings inside its write lock.
        await using AsyncServiceScope preflight = scopeFactory.CreateAsyncScope();
        ZoneEntity zone =
            await preflight
                .ServiceProvider.GetRequiredService<IZoneRepository>()
                .GetByIdAsync(zoneId, stoppingToken)
            ?? throw new NotFoundException("Zone", zoneId.ToString());
        RecordEntity record = BuildRecord(zoneId, request, zone.Name);
        RecordAnswerPolicy.Validate(zone, record);
        await ValidateClientGroupAsync(request.ClientGroupId, stoppingToken);

        IReadOnlyList<RecordEntity> existing = await preflight
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .ListByZoneIdAsync(zoneId, stoppingToken);

        if (existing.Count == 0)
        {
            if (request.Type != DnsResourceRecordTypeEnum.Soa)
                throw new ValidationException(
                    "A zone's very first record must be its own SOA record."
                );

            // Without an SOA at the apex the serial logic cannot find the SOA and every later
            // change would fail, so the first SOA must be named like the zone.
            if (!IsSameOwnerName(record.Name, zone.Name))
                throw new ValidationException(
                    $"A zone's SOA record must be at the zone's own name '{zone.Name}' (or '@'), not '{record.Name}'."
                );

            try
            {
                await zoneUpdateService.BootstrapZoneAsync(zoneId, [record], stoppingToken);
            }
            catch (InvalidOperationException exception)
            {
                throw TranslateZoneUpdateFailure(exception, zoneId);
            }
        }
        else
        {
            if (request.Type == DnsResourceRecordTypeEnum.Soa)
                throw new ConflictException(
                    "This zone already has an SOA record; edit it with PUT/PATCH instead of creating a second one."
                );

            try
            {
                await zoneUpdateService.ApplyChangesAsync(
                    zoneId,
                    [record],
                    [],
                    stoppingToken: stoppingToken
                );
            }
            catch (InvalidOperationException exception)
            {
                throw TranslateZoneUpdateFailure(exception, zoneId);
            }
        }

        return CreatedAtAction(nameof(Get), new { zoneId, id = record.Id }, ToDetail(record));
    }

    /// <summary>
    ///     This action replaces a record's fields, keeping its id. Returns 400 when the name is not
    ///     a valid DNS name or is neither the zone's name nor below it, or the data does not fit
    ///     the record type (an APL item must be in canonical form, RFC 3123 §4), 404 when the
    ///     record does not exist or belongs to another zone, and 409 when the edit would change the
    ///     type to or from SOA or rename the SOA record (a zone has exactly one SOA). Requires
    ///     <c>zones:write</c>. Omitted answer policy fields are preserved. An explicit null clears
    ///     that field. The saved record is static and does not expire through scavenging.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission("zones:write")]
    [SwaggerRequestExample(typeof(RecordWriteRequest), typeof(RecordWriteRequestExample))]
    public async Task<IActionResult> Replace(
        Guid zoneId,
        Guid id,
        RecordWriteRequest request,
        CancellationToken stoppingToken
    )
    {
        // A tracked preflight row could hide a concurrent policy edit from the journal.
        await using AsyncServiceScope preflight = scopeFactory.CreateAsyncScope();
        RecordEntity existingRecord = await preflight
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .GetByIdAsync(id, stoppingToken);
        if (existingRecord is null || existingRecord.ZoneId != zoneId)
            throw new NotFoundException("Record", id.ToString());

        string ownerName = await ResolveOwnerNameAsync(
            preflight.ServiceProvider,
            zoneId,
            request.Name,
            stoppingToken
        );
        ThrowIfEditMovesSoa(existingRecord, request.Type, ownerName);

        string dataJson = RecordDataValidator.EncodeDataOrThrow(request.Type, request.Data);
        await ValidateClientGroupAsync(request.ClientGroupId, stoppingToken);

        try
        {
            await zoneUpdateService.ApplyRecordEditAsync(
                zoneId,
                id,
                record =>
                {
                    record.Name = ownerName;
                    record.Type = request.Type;
                    record.Class = request.Class;
                    record.TimeToLiveSeconds = request.TimeToLiveSeconds;
                    record.DataJson = dataJson;
                    record.IsDisabled = request.IsDisabled;
                    record.Comments = request.Comments;
                    record.ExcludeFromSync = request.ExcludeFromSync;
                    if (request.ClientGroupIdSpecified)
                        record.ClientGroupId = request.ClientGroupId;
                    if (request.FailoverPrioritySpecified)
                        record.FailoverPriority = request.FailoverPriority;

                    MakeStaticUnlessPolicyApplies(record);
                },
                stoppingToken
            );
        }
        catch (InvalidOperationException exception)
        {
            throw TranslateZoneUpdateFailure(exception, zoneId, id);
        }

        return NoContent();
    }

    /// <summary>
    ///     This action updates a record as an RFC 7396 merge patch: an absent field is unchanged, a
    ///     JSON <c>null</c> clears a nullable field, and any other value replaces it. Returns 400 for
    ///     a <c>name</c> that is not a valid DNS name or is neither the zone's name nor below it.
    ///     Changing <c>type</c> without new <c>data</c> re-checks the existing data against the new
    ///     type and returns 400 if it does not fit (as does new APL data that is not in canonical
    ///     form, RFC 3123 §4), and 409 when the patch would change the type to or from SOA or
    ///     rename the SOA record. The saved record is static and does not expire through scavenging.
    ///     Requires <c>zones:write</c>.
    /// </summary>
    [HttpPatch("{id:guid}")]
    [RequirePermission("zones:write")]
    [SwaggerRequestExample(typeof(JsonElement), typeof(RecordPatchRequestExample))]
    public async Task<IActionResult> Patch(
        Guid zoneId,
        Guid id,
        [FromBody] JsonElement patch,
        CancellationToken stoppingToken
    )
    {
        // A tracked preflight row could hide a concurrent policy edit from the journal.
        await using AsyncServiceScope preflight = scopeFactory.CreateAsyncScope();
        RecordEntity existingRecord = await preflight
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .GetByIdAsync(id, stoppingToken);
        if (existingRecord is null || existingRecord.ZoneId != zoneId)
            throw new NotFoundException("Record", id.ToString());

        DnsResourceRecordTypeEnum? patchedType = patch.TryGetMergePatchField(
            "type",
            out JsonElement type
        )
            ? type.GetEnumName<DnsResourceRecordTypeEnum>("type")
            : null;

        string patchedName = null;
        if (patch.TryGetMergePatchField("name", out JsonElement patchName))
            patchedName = await ResolveOwnerNameAsync(
                preflight.ServiceProvider,
                zoneId,
                patchName.GetString(),
                stoppingToken
            );

        bool groupSpecified = patch.TryGetMergePatchField("clientGroupId", out JsonElement group);
        Guid? clientGroupId = null;
        if (groupSpecified && group.ValueKind != JsonValueKind.Null)
        {
            if (group.ValueKind != JsonValueKind.String || !group.TryGetGuid(out Guid parsed))
                throw new ValidationException("'clientGroupId' must be a GUID or null.");
            clientGroupId = parsed;
        }
        await ValidateClientGroupAsync(clientGroupId, stoppingToken);

        bool prioritySpecified = patch.TryGetMergePatchField(
            "failoverPriority",
            out JsonElement priority
        );
        int? failoverPriority = null;
        if (prioritySpecified && priority.ValueKind != JsonValueKind.Null)
        {
            patch.TryGetMergePatchInt32("failoverPriority", out int parsed, 0, ushort.MaxValue);
            failoverPriority = parsed;
        }

        try
        {
            await zoneUpdateService.ApplyRecordEditAsync(
                zoneId,
                id,
                record =>
                {
                    // Validate against the row under the journal lock. Another edit can change
                    // the type or data between the preflight and the write.
                    DnsResourceRecordTypeEnum effectiveType = patchedType ?? record.Type;
                    ThrowIfEditMovesSoa(record, effectiveType, patchedName ?? record.Name);
                    if (patch.TryGetMergePatchField("data", out JsonElement data))
                        record.DataJson = RecordDataValidator.EncodeDataOrThrow(
                            effectiveType,
                            data
                        );
                    else if (effectiveType != record.Type)
                        record.DataJson = ReencodePatchedType(record.DataJson, effectiveType);

                    if (patchedName is not null)
                        record.Name = patchedName;
                    record.Type = effectiveType;

                    if (patch.TryGetMergePatchField("class", out JsonElement dnsClass))
                        record.Class = dnsClass.GetEnumName<DnsClassEnum>("class");

                    if (
                        patch.TryGetMergePatchField(
                            "timeToLiveSeconds",
                            out JsonElement timeToLiveSeconds
                        )
                    )
                        record.TimeToLiveSeconds = timeToLiveSeconds.GetUInt32();

                    if (patch.TryGetMergePatchField("isDisabled", out JsonElement isDisabled))
                        record.IsDisabled = isDisabled.GetBoolean();

                    if (patch.TryGetMergePatchField("comments", out JsonElement comments))
                        record.Comments =
                            comments.ValueKind == JsonValueKind.Null ? null : comments.GetString();

                    if (
                        patch.TryGetMergePatchField(
                            "excludeFromSync",
                            out JsonElement excludeFromSync
                        )
                    )
                        record.ExcludeFromSync = excludeFromSync.GetBoolean();

                    if (groupSpecified)
                        record.ClientGroupId = clientGroupId;
                    if (prioritySpecified)
                        record.FailoverPriority = failoverPriority;

                    MakeStaticUnlessPolicyApplies(record);
                },
                stoppingToken
            );
        }
        catch (InvalidOperationException exception)
        {
            throw TranslateZoneUpdateFailure(exception, zoneId, id);
        }

        return NoContent();
    }

    /// <summary>
    ///     This action removes a record from the zone. The SOA record cannot be removed (409),
    ///     since every zone must keep exactly one; delete the zone instead. Requires
    ///     <c>zones:write</c>.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission("zones:write")]
    public async Task<IActionResult> Delete(Guid zoneId, Guid id, CancellationToken stoppingToken)
    {
        try
        {
            await zoneUpdateService.ApplyRecordRemovalAsync(zoneId, id, stoppingToken);
        }
        catch (InvalidOperationException exception)
        {
            throw TranslateZoneUpdateFailure(exception, zoneId, id);
        }

        return NoContent();
    }

    /// <summary>
    ///     This method builds a new, unsaved record entity from a create request, checking and
    ///     normalizing its type-specific data and resolving an owner name of "@" to
    ///     <paramref name="zoneName" />.
    /// </summary>
    private static RecordEntity BuildRecord(
        Guid zoneId,
        RecordWriteRequest request,
        string zoneName
    )
    {
        string dataJson = RecordDataValidator.EncodeDataOrThrow(request.Type, request.Data);

        return new RecordEntity
        {
            Id = Guid.NewGuid(),
            ZoneId = zoneId,
            Name = ResolveOwnerName(request.Name, zoneName),
            Type = request.Type,
            Class = request.Class,
            TimeToLiveSeconds = request.TimeToLiveSeconds,
            DataJson = dataJson,
            IsDisabled = request.IsDisabled,
            Comments = request.Comments,
            ExcludeFromSync = request.ExcludeFromSync,
            ClientGroupId = request.ClientGroupId,
            FailoverPriority = request.FailoverPriority,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>
    ///     This method turns the owner name "@" into the zone's own name, then refuses any name
    ///     that is neither the zone's name nor below it with <see cref="ValidationException" />
    ///     (400). RFC 1035 §5.1: "A free standing @ is used to denote the current origin." The
    ///     API takes full names without a trailing dot, so it never appends the zone name to
    ///     "www"; such a name would be stored as written and never answered, so the message
    ///     suggests the full name instead.
    /// </summary>
    private static string ResolveOwnerName(string name, string zoneName)
    {
        string resolved = name == "@" ? zoneName : name;
        ThrowIfNotInZone(resolved, zoneName);
        return resolved;
    }

    /// <summary>
    ///     This method throws <see cref="ValidationException" /> when <paramref name="name" /> is
    ///     not a valid DNS name, or is not the zone's name or a name below it. It compares labels,
    ///     not text: "wwwexample.test" ends with the text "example.test" but is not below that
    ///     zone. Labels compare case-insensitively (RFC 4343), which <see cref="DnsName" />
    ///     equality implements.
    /// </summary>
    private static void ThrowIfNotInZone(string name, string zoneName)
    {
        // A name that does not parse gets its own message: suggesting the zone suffix would be
        // wrong for "ü.example.test", which is in the zone but needs its xn-- form.
        if (string.IsNullOrWhiteSpace(name) || !DnsName.TryParse(name, out DnsName owner))
            throw new ValidationException(
                $"'{name}' is not a valid DNS name; use ASCII labels, with an internationalized label in its xn-- form."
            );

        if (
            DnsName.TryParse(zoneName, out DnsName zone)
            && owner.Labels.Count >= zone.Labels.Count
            && owner.Suffix(owner.Labels.Count - zone.Labels.Count) == zone
        )
            return;

        string trimmedZone = zoneName.TrimEnd('.');
        throw new ValidationException(
            $"'{name}' is not in zone '{trimmedZone}'; did you mean '{name.TrimEnd('.')}.{trimmedZone}'?"
        );
    }

    /// <summary>
    ///     This method resolves and checks an owner name for an edit by loading the zone's name.
    ///     Returns 404 when the zone does not exist and 400 when the name is not in the zone.
    /// </summary>
    private static async Task<string> ResolveOwnerNameAsync(
        IServiceProvider services,
        Guid zoneId,
        string name,
        CancellationToken stoppingToken
    )
    {
        ZoneEntity zone =
            await services.GetRequiredService<IZoneRepository>().GetByIdAsync(zoneId, stoppingToken)
            ?? throw new NotFoundException("Zone", zoneId.ToString());
        return ResolveOwnerName(name, zone.Name);
    }

    private static string ReencodePatchedType(string dataJson, DnsResourceRecordTypeEnum type)
    {
        try
        {
            return RecordDataValidator.EncodeDataFromJsonOrThrow(type, dataJson);
        }
        catch (ValidationException exception)
        {
            throw new ValidationException(
                $"Changing this record's type to '{type}' requires also supplying 'data' in a shape that type understands: {exception.Message}"
            );
        }
    }

    private async Task ValidateClientGroupAsync(
        Guid? clientGroupId,
        CancellationToken stoppingToken
    )
    {
        if (
            clientGroupId is Guid id
            && await clientGroupRepository.GetByIdAsync(id, stoppingToken)
                is not { IsDisabled: false }
        )
            throw new ValidationException("'clientGroupId' must identify an enabled client group.");
    }

    private static void MakeStaticUnlessPolicyApplies(RecordEntity record)
    {
        // An ordinary edit opts the row out of scavenging. Keep the timestamp on a policy
        // assignment so the journal refuses to assign an answer policy to a dynamic row.
        if (!record.HasAnswerPolicy())
            record.DynamicRefreshedUtc = null;
    }

    /// <summary>
    ///     This method compares two owner names case-insensitively, ignoring one trailing dot.
    /// </summary>
    private static bool IsSameOwnerName(string first, string second) =>
        string.Equals(
            (first ?? string.Empty).TrimEnd('.'),
            (second ?? string.Empty).TrimEnd('.'),
            StringComparison.OrdinalIgnoreCase
        );

    /// <summary>
    ///     This method throws <see cref="ConflictException" /> when an edit would change a record's
    ///     type to or from SOA, or rename the SOA record. A zone has exactly one SOA, at its apex
    ///     (RFC 1034 §4.2.1). Owner names compare case-insensitively without a trailing dot.
    /// </summary>
    private static void ThrowIfEditMovesSoa(
        RecordEntity existingRecord,
        DnsResourceRecordTypeEnum newType,
        string newName
    )
    {
        bool isSoa = existingRecord.Type == DnsResourceRecordTypeEnum.Soa;
        bool typeChanged = existingRecord.Type != newType;
        bool renamed =
            isSoa
            && !string.Equals(
                (existingRecord.Name ?? string.Empty).TrimEnd('.'),
                (newName ?? string.Empty).TrimEnd('.'),
                StringComparison.OrdinalIgnoreCase
            );

        if ((typeChanged && (isSoa || newType == DnsResourceRecordTypeEnum.Soa)) || renamed)
            throw new ConflictException(
                "A record's type cannot be changed to or from SOA, and the SOA record cannot be renamed: a zone has exactly one SOA, at its apex (RFC 1034 section 4.2.1). Edit the SOA's fields instead."
            );
    }

    /// <summary>
    ///     This method maps an <see cref="InvalidOperationException" /> from
    ///     <see cref="IZoneUpdateService" /> to a REST exception by the message wording
    ///     <see cref="ZoneUpdateService" /> uses: a missing zone or record becomes
    ///     <see cref="NotFoundException" /> and a repeated bootstrap or a zone without an apex SOA
    ///     becomes <see cref="ConflictException" />. An unrecognized message is not guessed at; it becomes
    ///     a <see cref="NinlilException" />, which still yields a <c>ProblemDetails</c> response.
    /// </summary>
    /// <param name="exception">The exception raised by the <see cref="IZoneUpdateService" /> call.</param>
    /// <param name="zoneId">The zone the failing call was made against.</param>
    /// <param name="recordId">
    ///     The record the failing call was made against, or <see langword="null" /> when there is
    ///     none yet (such as the bootstrap branch of <see cref="Create" />).
    /// </param>
    /// <returns>The exception this controller should throw in place of <paramref name="exception" />.</returns>
    private static Exception TranslateZoneUpdateFailure(
        InvalidOperationException exception,
        Guid zoneId,
        Guid? recordId = null
    )
    {
        string message = exception.Message;

        if (message.StartsWith("No zone with id", StringComparison.Ordinal))
            return new NotFoundException("Zone", zoneId.ToString());

        if (
            message.Contains(
                "already has records; it cannot be bootstrapped again",
                StringComparison.Ordinal
            )
        )
            return new ConflictException(message);

        if (
            message.StartsWith("An edit cannot change", StringComparison.Ordinal)
            || message.StartsWith(
                "A zone's own SOA record cannot be deleted",
                StringComparison.Ordinal
            )
        )
            return new ConflictException(message);

        // A zone with records but no SOA at its apex. The caller can fix it by adding the SOA, so
        // it is a conflict with the zone's state, not a server fault.
        if (message.Contains("has no SOA record to increment", StringComparison.Ordinal))
            return new ConflictException(message);

        if (
            recordId is not null
            && message.StartsWith("No record with id", StringComparison.Ordinal)
        )
            return new NotFoundException("Record", recordId.Value.ToString());

        // Most likely a stored SOA that cannot be decoded: an internal state the caller could not
        // have avoided, so not a 400, 404 or 409.
        return new NinlilException(message, exception);
    }

    /// <summary>
    ///     This method re-serializes a record's stored <c>DataJson</c>, which is always in the
    ///     PascalCase shape <c>Ninlil.Common.Serializer.JsonSerializer</c> produces (the shape the
    ///     wire codecs, AXFR/IXFR and dynamic update use), into the camelCase the rest of the API
    ///     uses. It is done only on the way out: storing camelCase from this controller while the
    ///     other write paths store PascalCase would leave <c>RecordEntity.DataJson</c> in mixed
    ///     shapes.
    /// </summary>
    private static string ToCamelCaseDataJson(DnsResourceRecordTypeEnum type, string dataJson)
    {
        if (!DnsRecordDataCodecRegistry.TryGetZoneCodec(type, out IDnsRecordDataCodec codec))
            return dataJson;

        object typedData = Ninlil.Common.Serializer.JsonSerializer.Deserialize(
            codec.DataType,
            dataJson
        );

        return Ninlil.Common.Serializer.JsonSerializer.Serialize(
            codec.DataType,
            typedData,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }
        );
    }

    /// <summary>
    ///     This method converts a record entity to its API representation, with its data as
    ///     structured JSON rather than an escaped string.
    /// </summary>
    private static RecordDetail ToDetail(RecordEntity record)
    {
        using JsonDocument document = JsonDocument.Parse(
            ToCamelCaseDataJson(record.Type, record.DataJson)
        );

        return new RecordDetail(
            record.Id,
            record.ZoneId,
            record.Name,
            record.Type,
            record.Class,
            record.TimeToLiveSeconds,
            document.RootElement.Clone(),
            record.IsDisabled,
            record.Comments,
            record.ExcludeFromSync,
            record.CreatedAtUtc,
            record.UpdatedAtUtc,
            record.DynamicRefreshedUtc,
            record.ClientGroupId,
            record.FailoverPriority,
            record.ManagedByFeature
        );
    }
}
