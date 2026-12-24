using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.MasterFile;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Acme.Caa;
using Ninlil.Dns.Server.Authoritative.CatalogSync;
using Ninlil.Dns.Server.Authoritative.Dnssec;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Dns.Server.Authoritative.Ptr;
using Ninlil.Dns.Server.Authoritative.Resolution;
using Ninlil.Dns.Server.Authoritative.Scavenging;
using Ninlil.Dns.Server.Authoritative.ZoneFiles;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Dnssec.Algorithms;
using Ninlil.Dns.Server.Forwarding;
using Ninlil.Web.Examples.Zones;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Routing;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     This controller manages the DNS zones this server hosts or refers to: creating, updating
///     and deleting a zone's settings (name, type, DNSSEC, transfer, update policy, forwarding,
///     cloud sync, apex ANAME, record aging, CAA and PTR management), catalog-zone membership,
///     and on-demand scavenging and reconciliation. <see cref="RecordsController" /> manages a zone's records.
///     Reads need <c>zones:read</c> and changes need <c>zones:write</c>. Every change publishes a
///     <see cref="DnsZoneChangedEvent" />.
/// </summary>
/// <param name="zoneRepository">Reads and writes zones.</param>
/// <param name="recordRepository">Removes a deleted zone's records and checks answer policies.</param>
/// <param name="dnssecKeyRepository">
///     Removes a deleted zone's DNSSEC keys (see <see cref="DnssecKeysController" />).
///     <see cref="Ninlil.Dns.Data.Abstractions.Entity.DnssecKeyEntity" /> refers to its zone by
///     the zone id only, and MongoDB has no cascade delete, so the keys are removed explicitly,
///     like the records.
/// </param>
/// <param name="tsigKeyRepository">
///     Checks that a zone's <c>tsigKeyName</c> does not name a cluster key.
/// </param>
/// <param name="unitOfWork">Commits staged changes.</param>
/// <param name="eventPublisher">
///     Publishes <see cref="DnsZoneChangedEvent" /> after a change is saved, so
///     <c>AuthoritativeZoneCache</c> reloads the zone, <c>SignedZoneCache</c> re-signs it if
///     needed, and configured secondaries are notified.
/// </param>
/// <param name="catalogZoneMembershipService">
///     Handles <see cref="JoinCatalog" />, <see cref="LeaveCatalog" /> and
///     <see cref="ListCatalogMembers" />.
/// </param>
/// <param name="caaRecordReconciliationService">
///     Runs <see cref="ReconcileCaa" />; it is the same instance
///     <c>CaaRecordReconciliationEventSubscriber</c> uses, so on-demand and automatic passes
///     behave the same.
/// </param>
/// <param name="ptrSyncService">
///     Runs <see cref="ReconcilePtr" />; it is the same instance <c>PtrSyncEventSubscriber</c>
///     uses.
/// </param>
/// <param name="scavengingService">
///     Runs <see cref="Scavenge" /> using the same eligibility checks as scheduled scavenging.
/// </param>
/// <param name="signedZoneCache">
///     This node's signing cache, read for <c>ZoneDetail.dnssecServedUnsigned</c>.
/// </param>
/// <param name="zoneWriteSerializer">Serializes a zone's settings and record writes.</param>
/// <param name="zoneWriteTransactions">Protects the same changes across database writers.</param>
/// <param name="definitionParser">Parses forwarder definitions without resolving host names.</param>
/// <param name="forwardingProxy">Checks whether the configured proxy can carry zone forwarders.</param>
[ApiController]
[Route("api/zones")]
public class ZonesController(
    IZoneRepository zoneRepository,
    IRecordRepository recordRepository,
    IDnssecKeyRepository dnssecKeyRepository,
    ITsigKeyRepository tsigKeyRepository,
    IUnitOfWork unitOfWork,
    IDnsServerEventPublisher eventPublisher,
    CatalogZoneMembershipService catalogZoneMembershipService,
    CaaRecordReconciliationService caaRecordReconciliationService,
    PtrSyncService ptrSyncService,
    DnsScavengingService scavengingService,
    SignedZoneCache signedZoneCache,
    IZoneWriteSerializer zoneWriteSerializer,
    IZoneWriteTransactionFactory zoneWriteTransactions,
    IUpstreamForwarderDefinitionParser definitionParser,
    ForwardingProxy forwardingProxy
) : ControllerBase
{
    /// <summary>
    ///     This constant contains the highest NSEC3 iteration count the API accepts. This server's
    ///     own validating resolver (<c>DenialOfExistenceValidator.MaxNsec3Iterations</c>) treats a
    ///     zone above it as insecure, and RFC 9276 §3.2 lets other validators do the same, so a
    ///     zone signed with more would not be validated as secure.
    /// </summary>
    internal const ushort MaximumNsec3Iterations = 150;

    // Limit both intervals so their sum stays within the range used to calculate expiration.
    private static readonly TimeSpan MinimumAgingInterval = TimeSpan.FromTicks(1);
    private static readonly TimeSpan MaximumAgingInterval = TimeSpan.FromDays(3650);

    private UserZoneAccess Access => HttpContext.Features.Get<UserZoneAccess>();

    /// <summary>
    ///     Lists the zones accessible to the caller, one page at a time. The total counts only
    ///     those zones. Requires <c>zones:read</c>.
    /// </summary>
    [HttpGet]
    [ReadFromReplica]
    [RequirePermission("zones:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ZoneDetailPagedResultExample))]
    public async Task<ActionResult<PagedResult<ZoneDetail>>> List(
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    )
    {
        (int skip, int take) = (pagination ?? new PaginationQuery()).Normalize();

        // The page and the total count are both computed by the storage engine (ORDER
        // BY/OFFSET/LIMIT or the MongoDB equivalent), not by loading every zone into memory.
        Guid[] grants = Access.AllowedZoneIds;
        IReadOnlyList<ZoneEntity> zones = grants is null
            ? await zoneRepository.SearchAsync(skip, take, stoppingToken)
            : await zoneRepository.SearchAllowedAsync(grants, skip, take, stoppingToken);
        int totalCount = grants is null
            ? await zoneRepository.CountAsync(stoppingToken)
            : await zoneRepository.CountAllowedAsync(grants, stoppingToken);

        return Ok(new PagedResult<ZoneDetail>([.. zones.Select(ToDetail)], skip, take, totalCount));
    }

    /// <summary>
    ///     This action returns one zone's settings. Returns 404 for an unknown id. Requires
    ///     <c>zones:read</c>.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ReadFromReplica]
    [RequirePermission("zones:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ZoneDetailExample))]
    public async Task<ActionResult<ZoneDetail>> Get(Guid id, CancellationToken stoppingToken)
    {
        ZoneEntity zone = await zoneRepository.GetByIdAsync(id, stoppingToken);
        if (zone is null)
            throw new NotFoundException("Zone", id.ToString());

        return Ok(ToDetail(zone));
    }

    /// <summary>Downloads the stored zone records as a DNS master file. Requires <c>zones:read</c>.</summary>
    [HttpGet("{id:guid}/export")]
    [RequirePermission("zones:read")]
    [Produces("text/dns")]
    [ProducesResponseType<string>(StatusCodes.Status200OK)]
    public async Task<ContentResult> ExportMasterFile(
        Guid id,
        [FromServices] ZoneFileImportService service,
        CancellationToken stoppingToken
    )
    {
        string text = await service.ExportAsync(id, stoppingToken);
        Response.Headers.ContentDisposition = "attachment; filename=zone.dns";
        return Content(text, "text/dns");
    }

    /// <summary>Previews or applies a DNS master file to a primary zone. Requires <c>zones:write</c>.</summary>
    [HttpPost("{id:guid}/import")]
    [RequirePermission("zones:write")]
    [RequestSizeLimit(6L * MasterFileReader.MaximumBytes + 4096)]
    [ProducesResponseType<ZoneFileImportResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [SwaggerRequestExample(typeof(ZoneFileImportRequest), typeof(ZoneFileImportRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ZoneFileImportResultExample))]
    public async Task<ActionResult<ZoneFileImportResult>> ImportMasterFile(
        Guid id,
        ZoneFileImportRequest request,
        [FromServices] ZoneFileImportService service,
        CancellationToken stoppingToken
    ) =>
        Ok(
            await service.ImportAsync(
                id,
                request.Text,
                request.Origin,
                request.Mode,
                request.DryRun,
                stoppingToken
            )
        );

    /// <summary>Previews or creates a primary zone from a DNS master file. Requires <c>zones:write</c>.</summary>
    [HttpPost("import")]
    [RequirePermission("zones:write")]
    [RequestSizeLimit(6L * MasterFileReader.MaximumBytes + 4096)]
    [ProducesResponseType<ZoneFileImportResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ZoneFileImportResult>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [SwaggerRequestExample(typeof(ZoneFileImportRequest), typeof(ZoneFileImportRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ZoneFileImportResultExample))]
    public async Task<ActionResult<ZoneFileImportResult>> CreateFromMasterFile(
        ZoneFileImportRequest request,
        [FromServices] ZoneFileImportService service,
        CancellationToken stoppingToken
    )
    {
        ZoneFileImportResult result = await service.ImportAsync(
            null,
            request.Text,
            request.Origin,
            request.Mode,
            request.DryRun,
            stoppingToken
        );
        if (result.DryRun)
            return Ok(result);

        return CreatedAtAction(nameof(Get), new { id = result.ZoneId }, result);
    }

    /// <summary>
    ///     This action creates a zone with no records, not even an SOA; add them through
    ///     <c>/api/zones/{zoneId}/records</c>. Returns 400 for an invalid zone name, a PTR prefix
    ///     length, an NSEC3 iteration count above 150, a TSIG key name that names a cluster key,
    ///     an invalid update principal pattern or network, an invalid aging duration, or an invalid
    ///     ANAME configuration. Returns 409 when the name is taken.
    ///     Requires <c>zones:write</c>.
    /// </summary>
    [HttpPost]
    [RequirePermission("zones:write")]
    [SwaggerRequestExample(typeof(ZoneWriteRequest), typeof(ZoneWriteRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status201Created, typeof(ZoneDetailExample))]
    public async Task<ActionResult<ZoneDetail>> Create(
        ZoneWriteRequest request,
        CancellationToken stoppingToken
    )
    {
        if (!DnsName.TryParse(request?.Name, out DnsName _))
            throw new ValidationException($"'{request?.Name}' is not a valid DNS zone name.");

        if (await zoneRepository.FindByNameAsync(request.Name, stoppingToken) is not null)
            throw new ConflictException($"A zone named '{request.Name}' already exists.");

        ValidateDnssecAlgorithm(request.DnssecAlgorithm);
        ValidateNsec3Iterations(request.Nsec3Iterations);
        ValidatePtrIpv4PrefixLength(request.PtrIpv4PrefixLength);
        ValidatePtrIpv6PrefixLength(request.PtrIpv6PrefixLength);
        await ValidateTsigKeyNameAsync(request.TsigKeyName, stoppingToken);
        List<string> updateTsigKeyNames = await NormalizeBoundKeyNamesAsync(
            request.UpdateTsigKeyNames,
            "updateTsigKeyNames",
            stoppingToken
        );
        List<string> transferTsigKeyNames = await NormalizeBoundKeyNamesAsync(
            request.TransferTsigKeyNames,
            "transferTsigKeyNames",
            stoppingToken
        );

        ZoneEntity zone = new() { Id = Guid.NewGuid(), CreatedAtUtc = DateTimeOffset.UtcNow };
        ApplyWrite(zone, request, updateTsigKeyNames, transferTsigKeyNames);

        await zoneRepository.AddAsync(zone, stoppingToken);
        await unitOfWork.SaveChangesAsync(stoppingToken);

        // AuthoritativeZoneCache simply caches the empty zone, ready for its first record (the SOA)
        // to be added through RecordsController.
        eventPublisher.Publish(new DnsZoneChangedEvent(DateTimeOffset.UtcNow, zone.Id, zone.Name));

        return CreatedAtAction(nameof(Get), new { id = zone.Id }, ToDetail(zone));
    }

    /// <summary>
    ///     This action replaces a zone's settings. Validation and errors are as for
    ///     <see cref="Create" />, plus 404 for an unknown id. GSS-TSIG, unsigned update policy
    ///     and aging fields keep their current values when omitted. An omitted or null
    ///     <c>anameTarget</c> clears the target. Clear answer policies on records before enabling
    ///     DNSSEC or changing away from Primary. Requires <c>zones:write</c>.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission("zones:write")]
    [SwaggerRequestExample(typeof(ZoneWriteRequest), typeof(ZoneWriteRequestExample))]
    public async Task<IActionResult> Replace(
        Guid id,
        ZoneWriteRequest request,
        CancellationToken stoppingToken
    )
    {
        // Record writers check these settings under the same lock and transaction.
        using IDisposable zoneLock = await zoneWriteSerializer.AcquireAsync(id, stoppingToken);
        await using IUnitOfWorkTransaction transaction = await zoneWriteTransactions.BeginAsync(
            id,
            stoppingToken
        );
        ZoneEntity zone = await zoneRepository.GetByIdAsync(id, stoppingToken);
        if (zone is null)
            throw new NotFoundException("Zone", id.ToString());

        if (!DnsName.TryParse(request?.Name, out DnsName _))
            throw new ValidationException($"'{request?.Name}' is not a valid DNS zone name.");

        if (
            Access.AllowedZoneIds is not null
            && ZoneAuthority.From(zone) != ZoneAuthority.From(request)
        )
            return Forbid();

        ZoneEntity existingByName = await zoneRepository.FindByNameAsync(
            request.Name,
            stoppingToken
        );
        if (existingByName is not null && existingByName.Id != id)
            throw new ConflictException($"A zone named '{request.Name}' already exists.");

        ValidateDnssecAlgorithm(request.DnssecAlgorithm);
        ValidateNsec3Iterations(request.Nsec3Iterations);
        ValidatePtrIpv4PrefixLength(request.PtrIpv4PrefixLength);
        ValidatePtrIpv6PrefixLength(request.PtrIpv6PrefixLength);
        await ValidateTsigKeyNameAsync(request.TsigKeyName, stoppingToken);
        List<string> updateTsigKeyNames = await NormalizeBoundKeyNamesAsync(
            request.UpdateTsigKeyNames,
            "updateTsigKeyNames",
            stoppingToken
        );
        List<string> transferTsigKeyNames = await NormalizeBoundKeyNamesAsync(
            request.TransferTsigKeyNames,
            "transferTsigKeyNames",
            stoppingToken
        );

        ApplyWrite(zone, request, updateTsigKeyNames, transferTsigKeyNames);
        await ValidateAnswerPolicySettingsAsync(zone, stoppingToken);

        zone.UpdatedAtUtc = DateTimeOffset.UtcNow;
        zoneRepository.Update(zone);
        await unitOfWork.SaveChangesAsync(stoppingToken);
        if (transaction is not null)
            await transaction.CommitAsync(stoppingToken);

        eventPublisher.Publish(new DnsZoneChangedEvent(DateTimeOffset.UtcNow, zone.Id, zone.Name));

        return NoContent();
    }

    /// <summary>
    ///     This action updates a zone's settings as an RFC 7396 merge patch: an absent field is
    ///     unchanged, a JSON <c>null</c> clears a nullable field, and any other value replaces it.
    ///     Returns 400 for an invalid name, PTR prefix length, NSEC3 iteration count (above 150),
    ///     an invalid update principal pattern or network, an invalid aging duration, or an invalid
    ///     ANAME configuration. To enable signing or change away from Primary on a zone with an
    ///     ANAME, clear <c>anameTarget</c> in the same patch. Clear answer policies on records
    ///     before either change. Returns 404 for an unknown id and 409 when a new name is taken.
    ///     Requires <c>zones:write</c>.
    /// </summary>
    [HttpPatch("{id:guid}")]
    [RequirePermission("zones:write")]
    [SwaggerRequestExample(typeof(JsonElement), typeof(ZonePatchRequestExample))]
    public async Task<IActionResult> Patch(
        Guid id,
        [FromBody] JsonElement patch,
        CancellationToken stoppingToken
    )
    {
        // Record writers check these settings under the same lock and transaction.
        using IDisposable zoneLock = await zoneWriteSerializer.AcquireAsync(id, stoppingToken);
        await using IUnitOfWorkTransaction transaction = await zoneWriteTransactions.BeginAsync(
            id,
            stoppingToken
        );
        ZoneEntity zone = await zoneRepository.GetByIdAsync(id, stoppingToken);
        if (zone is null)
            throw new NotFoundException("Zone", id.ToString());

        ZoneAuthority original = ZoneAuthority.From(zone);
        bool wasForwarder = UsesForwarderAddresses(zone.Type);
        if (patch.TryGetMergePatchField("name", out JsonElement name))
        {
            string newName = name.GetString();
            if (!DnsName.TryParse(newName, out DnsName _))
                throw new ValidationException($"'{newName}' is not a valid DNS zone name.");

            if (Access.AllowedZoneIds is not null && newName != zone.Name)
                return Forbid();

            ZoneEntity existingByName = await zoneRepository.FindByNameAsync(
                newName,
                stoppingToken
            );
            if (existingByName is not null && existingByName.Id != id)
                throw new ConflictException($"A zone named '{newName}' already exists.");

            zone.Name = newName;
        }

        if (patch.TryGetMergePatchField("type", out JsonElement type))
        {
            ZoneTypeEnum newType = type.GetEnumName<ZoneTypeEnum>("type");
            if (Access.AllowedZoneIds is not null && newType != zone.Type)
                return Forbid();
            zone.Type = newType;
        }

        if (patch.TryGetMergePatchField("isDnssecSigned", out JsonElement isDnssecSigned))
            zone.IsDnssecSigned = isDnssecSigned.GetBoolean();

        if (patch.TryGetMergePatchString("anameTarget", out string anameTarget, allowNull: true))
            zone.AnameTarget = anameTarget;

        zone.AnameTarget = ValidateAnameTarget(
            zone.AnameTarget,
            zone.Name,
            zone.Type,
            zone.IsDnssecSigned
        );

        if (patch.TryGetMergePatchField("dnssecAlgorithm", out JsonElement dnssecAlgorithm))
        {
            zone.DnssecAlgorithm =
                dnssecAlgorithm.ValueKind == JsonValueKind.Null
                    ? null
                    : dnssecAlgorithm.GetEnumName<DnssecAlgorithmEnum>("dnssecAlgorithm");
            ValidateDnssecAlgorithm(zone.DnssecAlgorithm);
        }

        if (
            patch.TryGetMergePatchField(
                "denialOfExistenceMode",
                out JsonElement denialOfExistenceMode
            )
        )
            zone.DenialOfExistenceMode =
                denialOfExistenceMode.GetEnumName<DnssecDenialOfExistenceModeEnum>(
                    "denialOfExistenceMode"
                );

        if (patch.TryGetMergePatchField("nsec3Iterations", out JsonElement nsec3Iterations))
        {
            ushort iterations = nsec3Iterations.GetUInt16();
            ValidateNsec3Iterations(iterations);
            zone.Nsec3Iterations = iterations;
        }

        if (patch.TryGetMergePatchField("nsec3SaltHex", out JsonElement nsec3SaltHex))
            zone.Nsec3SaltHex =
                nsec3SaltHex.ValueKind == JsonValueKind.Null ? null : nsec3SaltHex.GetString();

        if (patch.TryGetMergePatchField("isDisabled", out JsonElement isDisabled))
            zone.IsDisabled = isDisabled.GetBoolean();

        if (
            patch.TryGetMergePatchField(
                "primaryServerAddresses",
                out JsonElement primaryServerAddresses
            )
        )
            zone.PrimaryServerAddresses =
            [
                .. primaryServerAddresses.EnumerateArray().Select(element => element.GetString()),
            ];

        if (patch.TryGetMergePatchField("forwarderAddresses", out JsonElement forwarderAddresses))
        {
            zone.ForwarderAddresses =
            [
                .. forwarderAddresses.EnumerateArray().Select(element => element.GetString()),
            ];
            ValidateForwarderAddresses(zone.Type, zone.ForwarderAddresses);
        }
        else if (!wasForwarder)
            ValidateForwarderAddresses(zone.Type, zone.ForwarderAddresses);

        if (patch.TryGetMergePatchField("notifyAddresses", out JsonElement notifyAddresses))
            zone.NotifyAddresses =
            [
                .. notifyAddresses.EnumerateArray().Select(element => element.GetString()),
            ];

        if (patch.TryGetMergePatchField("tsigKeyName", out JsonElement tsigKeyName))
        {
            string newTsigKeyName =
                tsigKeyName.ValueKind == JsonValueKind.Null ? null : tsigKeyName.GetString();
            await ValidateTsigKeyNameAsync(newTsigKeyName, stoppingToken);
            zone.TsigKeyName = newTsigKeyName;
        }

        if (
            patch.TryGetMergePatchField(
                "dynamicUpdateEnabled",
                out JsonElement dynamicUpdateEnabled
            )
        )
            zone.DynamicUpdateEnabled = dynamicUpdateEnabled.GetBoolean();

        if (patch.TryGetMergePatchBoolean("gssUpdateEnabled", out bool gssUpdateEnabled))
            zone.GssUpdateEnabled = gssUpdateEnabled;

        if (
            patch.TryGetMergePatchStringList(
                "gssUpdatePrincipals",
                out List<string> gssUpdatePrincipals,
                allowNull: true
            )
        )
            zone.GssUpdatePrincipals = NormalizePrincipalPatterns(
                gssUpdatePrincipals,
                "gssUpdatePrincipals"
            );

        if (
            patch.TryGetMergePatchStringList(
                "gssUpdateProxyPrincipals",
                out List<string> gssUpdateProxyPrincipals,
                allowNull: true
            )
        )
            zone.GssUpdateProxyPrincipals = NormalizePrincipalPatterns(
                gssUpdateProxyPrincipals,
                "gssUpdateProxyPrincipals"
            );

        if (
            patch.TryGetMergePatchStringList(
                "unsignedUpdateNetworks",
                out List<string> unsignedUpdateNetworks,
                allowNull: true
            )
        )
            zone.UnsignedUpdateNetworks = NormalizeUnsignedUpdateNetworks(unsignedUpdateNetworks);

        if (patch.TryGetMergePatchBoolean("agingEnabled", out bool agingEnabled))
            zone.AgingEnabled = agingEnabled;

        if (
            patch.TryGetMergePatchDuration(
                "agingNoRefreshInterval",
                out TimeSpan noRefreshInterval,
                MinimumAgingInterval,
                MaximumAgingInterval
            )
        )
            zone.AgingNoRefreshInterval = noRefreshInterval;

        if (
            patch.TryGetMergePatchDuration(
                "agingRefreshInterval",
                out TimeSpan refreshInterval,
                MinimumAgingInterval,
                MaximumAgingInterval
            )
        )
            zone.AgingRefreshInterval = refreshInterval;

        if (patch.TryGetMergePatchField("validateDnssec", out JsonElement validateDnssec))
            zone.ValidateDnssec = validateDnssec.GetBoolean();

        if (patch.TryGetMergePatchField("updateTsigKeyNames", out JsonElement updateTsigKeyNames))
            zone.UpdateTsigKeyNames = await NormalizeBoundKeyNamesAsync(
                ReadStringList(updateTsigKeyNames),
                "updateTsigKeyNames",
                stoppingToken
            );

        if (
            patch.TryGetMergePatchField(
                "transferTsigKeyNames",
                out JsonElement transferTsigKeyNames
            )
        )
            zone.TransferTsigKeyNames = await NormalizeBoundKeyNamesAsync(
                ReadStringList(transferTsigKeyNames),
                "transferTsigKeyNames",
                stoppingToken
            );

        if (patch.TryGetMergePatchField("comments", out JsonElement comments))
            zone.Comments = comments.ValueKind == JsonValueKind.Null ? null : comments.GetString();

        if (
            patch.TryGetMergePatchField(
                "cloudProviderCredentialId",
                out JsonElement cloudProviderCredentialId
            )
        )
            zone.CloudProviderCredentialId =
                cloudProviderCredentialId.ValueKind == JsonValueKind.Null
                    ? null
                    : cloudProviderCredentialId.GetGuid();

        if (patch.TryGetMergePatchField("cloudProviderZoneId", out JsonElement cloudProviderZoneId))
            zone.CloudProviderZoneId =
                cloudProviderZoneId.ValueKind == JsonValueKind.Null
                    ? null
                    : cloudProviderZoneId.GetString();

        if (patch.TryGetMergePatchField("cloudSyncInterval", out JsonElement cloudSyncInterval))
            zone.CloudSyncInterval = JsonSerializer.Deserialize<TimeSpan>(
                cloudSyncInterval.GetRawText()
            );

        if (
            patch.TryGetMergePatchField(
                "autoManageCaaRecords",
                out JsonElement autoManageCaaRecords
            )
        )
            zone.AutoManageCaaRecords =
                autoManageCaaRecords.ValueKind == JsonValueKind.Null
                    ? null
                    : autoManageCaaRecords.GetBoolean();

        if (patch.TryGetMergePatchField("caaIssuerDomain", out JsonElement caaIssuerDomain))
            zone.CaaIssuerDomain =
                caaIssuerDomain.ValueKind == JsonValueKind.Null
                    ? null
                    : caaIssuerDomain.GetString();

        if (
            patch.TryGetMergePatchField(
                "autoManagePtrRecords",
                out JsonElement autoManagePtrRecords
            )
        )
            zone.AutoManagePtrRecords =
                autoManagePtrRecords.ValueKind == JsonValueKind.Null
                    ? null
                    : autoManagePtrRecords.GetBoolean();

        if (patch.TryGetMergePatchField("ptrIpv4PrefixLength", out JsonElement ptrIpv4PrefixLength))
        {
            int? value =
                ptrIpv4PrefixLength.ValueKind == JsonValueKind.Null
                    ? null
                    : ptrIpv4PrefixLength.GetInt32();
            ValidatePtrIpv4PrefixLength(value);
            zone.PtrIpv4PrefixLength = value;
        }

        if (patch.TryGetMergePatchField("ptrIpv6PrefixLength", out JsonElement ptrIpv6PrefixLength))
        {
            int? value =
                ptrIpv6PrefixLength.ValueKind == JsonValueKind.Null
                    ? null
                    : ptrIpv6PrefixLength.GetInt32();
            ValidatePtrIpv6PrefixLength(value);
            zone.PtrIpv6PrefixLength = value;
        }

        if (patch.TryGetMergePatchField("transferTransport", out JsonElement transferTransport))
            zone.TransferTransport = transferTransport.GetEnumName<ZoneTransferTransportEnum>(
                "transferTransport"
            );

        if (Access.AllowedZoneIds is not null && original != ZoneAuthority.From(zone))
            return Forbid();

        await ValidateAnswerPolicySettingsAsync(zone, stoppingToken);

        zone.UpdatedAtUtc = DateTimeOffset.UtcNow;
        zoneRepository.Update(zone);
        await unitOfWork.SaveChangesAsync(stoppingToken);
        if (transaction is not null)
            await transaction.CommitAsync(stoppingToken);

        eventPublisher.Publish(new DnsZoneChangedEvent(DateTimeOffset.UtcNow, zone.Id, zone.Name));

        return NoContent();
    }

    /// <summary>
    ///     This action deletes a zone with all its records and DNSSEC keys. Returns 404 for an
    ///     unknown id. Requires <c>zones:write</c>.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission("zones:write")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken stoppingToken)
    {
        ZoneEntity zone = await zoneRepository.GetByIdAsync(id, stoppingToken);
        if (zone is null)
            throw new NotFoundException("Zone", id.ToString());

        // Removed explicitly rather than by a relational cascade delete, which MongoDB lacks, so a
        // delete behaves the same on every storage engine.
        IReadOnlyList<RecordEntity> records = await recordRepository.ListByZoneIdAsync(
            id,
            stoppingToken
        );
        foreach (RecordEntity record in records)
            recordRepository.Remove(record);

        IReadOnlyList<DnssecKeyEntity> dnssecKeys = await dnssecKeyRepository.ListByZoneIdAsync(
            id,
            stoppingToken
        );
        foreach (DnssecKeyEntity dnssecKey in dnssecKeys)
            dnssecKeyRepository.Remove(dnssecKey);

        zoneRepository.Remove(zone);
        await unitOfWork.SaveChangesAsync(stoppingToken);

        // AuthoritativeZoneCache.ReloadZoneAsync drops a zone it can no longer find.
        eventPublisher.Publish(new DnsZoneChangedEvent(DateTimeOffset.UtcNow, zone.Id, zone.Name));

        return NoContent();
    }

    /// <summary>
    ///     This action lists the member zone names of an RFC 9432 catalog zone (a
    ///     <c>Catalog</c> zone or a
    ///     <c>SecondaryCatalog</c> copy), read from its stored PTR records.
    ///     Requires <c>zones:read</c>.
    /// </summary>
    [HttpGet("{id:guid}/catalog-members")]
    [ReadFromReplica]
    [RequirePermission("zones:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ZoneCatalogMembersResponseExample))]
    public async Task<ActionResult<ZoneCatalogMembersResponse>> ListCatalogMembers(
        Guid id,
        CancellationToken stoppingToken
    ) =>
        Ok(
            new ZoneCatalogMembersResponse(
                await catalogZoneMembershipService.ListMembersAsync(id, stoppingToken)
            )
        );

    /// <summary>
    ///     This action makes a <c>Primary</c> or
    ///     <c>CloudPrimary</c> zone that this server originates a member of a
    ///     <c>Catalog</c> zone it also originates. It writes the member's RFC
    ///     9432 PTR record into the catalog zone and adds every healthy cluster peer's address to
    ///     both zones' <c>notifyAddresses</c>, so the change reaches the cluster without manual
    ///     configuration. Requires <c>zones:write</c>.
    /// </summary>
    [HttpPost("{id:guid}/catalog-membership")]
    [RequirePermission("zones:write")]
    [SwaggerRequestExample(
        typeof(ZoneCatalogMembershipRequest),
        typeof(ZoneCatalogMembershipRequestExample)
    )]
    public async Task<IActionResult> JoinCatalog(
        Guid id,
        ZoneCatalogMembershipRequest request,
        CancellationToken stoppingToken
    )
    {
        await catalogZoneMembershipService.JoinAsync(
            id,
            request?.CatalogZoneId ?? Guid.Empty,
            stoppingToken
        );
        return NoContent();
    }

    /// <summary>
    ///     This action removes a zone from the catalog zone it belongs to, deleting its member PTR
    ///     record there. It does nothing if the zone belongs to no catalog. Requires
    ///     <c>zones:write</c>.
    /// </summary>
    [HttpDelete("{id:guid}/catalog-membership")]
    [RequirePermission("zones:write")]
    public async Task<IActionResult> LeaveCatalog(Guid id, CancellationToken stoppingToken)
    {
        await catalogZoneMembershipService.LeaveAsync(id, stoppingToken);
        return NoContent();
    }

    /// <summary>
    ///     This action runs one CAA reconciliation pass for the zone now and returns how many
    ///     records were added or removed, or why the pass was skipped. The same pass runs
    ///     automatically on each zone change; running it by hand is useful after changing the
    ///     server-wide CAA default. It uses the same logic as the automatic path. Returns 404 for an unknown id. Requires <c>zones:write</c>.
    /// </summary>
    [HttpPost("{id:guid}/reconcile-caa")]
    [RequirePermission("zones:write")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ZoneCaaReconciliationResponseExample))]
    public async Task<ActionResult<ZoneCaaReconciliationResponse>> ReconcileCaa(
        Guid id,
        CancellationToken stoppingToken
    )
    {
        if (await zoneRepository.GetByIdAsync(id, stoppingToken) is null)
            throw new NotFoundException("Zone", id.ToString());

        CaaReconciliationResult result = await caaRecordReconciliationService.ReconcileZoneAsync(
            id,
            stoppingToken
        );

        return Ok(
            new ZoneCaaReconciliationResponse(
                result.RecordsAdded,
                result.RecordsRemoved,
                result.Skipped,
                result.SkipReason
            )
        );
    }

    /// <summary>
    ///     This action runs one PTR (reverse-zone) sync pass for the zone now, with the same
    ///     logic the automatic path runs on each zone change, including RFC 2317 classless-delegation records
    ///     when the zone's <c>ptrIpv4PrefixLength</c> (or the server-wide default) calls for them.
    ///     Returns the records added and removed and the reverse zones touched, or why the pass was
    ///     skipped, and 404 for an unknown id. Requires <c>zones:write</c>.
    /// </summary>
    [HttpPost("{id:guid}/reconcile-ptr")]
    [RequirePermission("zones:write")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ZonePtrReconciliationResponseExample))]
    public async Task<ActionResult<ZonePtrReconciliationResponse>> ReconcilePtr(
        Guid id,
        CancellationToken stoppingToken
    )
    {
        if (await zoneRepository.GetByIdAsync(id, stoppingToken) is null)
            throw new NotFoundException("Zone", id.ToString());

        PtrReconciliationResult result = await ptrSyncService.ReconcileZoneAsync(id, stoppingToken);

        return Ok(
            new ZonePtrReconciliationResponse(
                result.RecordsAdded,
                result.RecordsRemoved,
                result.ReverseZonesTouched,
                result.Skipped,
                result.SkipReason
            )
        );
    }

    /// <summary>
    ///     Scavenges stale dynamic records in the zone now. Returns the number removed, or zero
    ///     when the zone cannot be scavenged or no records are stale. Returns 404 for an unknown
    ///     zone. Requires <c>zones:write</c>.
    /// </summary>
    [HttpPost("{id:guid}/scavenge")]
    [RequirePermission("zones:write")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ZoneScavengeResponseExample))]
    public async Task<ActionResult<ZoneScavengeResponse>> Scavenge(
        Guid id,
        CancellationToken stoppingToken
    )
    {
        int? deleted = await scavengingService.ScavengeZoneAsync(id, stoppingToken);
        if (deleted is null)
            throw new NotFoundException("Zone", id.ToString());

        return Ok(new ZoneScavengeResponse(deleted.Value));
    }

    /// <summary>
    ///     This method rejects a zone signing algorithm this server never signs with
    ///     (<see cref="DnssecAlgorithmRegistry.IsSigningProhibited" />). Null passes.
    /// </summary>
    /// <exception cref="ValidationException">The algorithm is prohibited for signing.</exception>
    private static void ValidateDnssecAlgorithm(DnssecAlgorithmEnum? algorithm)
    {
        if (algorithm is { } value && DnssecAlgorithmRegistry.IsSigningProhibited(value))
            throw new ValidationException(DnssecAlgorithmRegistry.DescribeSigningRefusal(value));
    }

    /// <summary>
    ///     This method checks a PTR IPv4 reverse-zone prefix length: <see langword="null" /> or 24
    ///     to 30 inclusive. 24 is the octet boundary; 25 to 30 are the classless (RFC 2317) lengths
    ///     that can be delegated. A shorter prefix would span more than one octet, which is not
    ///     supported, and 31 or 32 leaves no usable host range.
    /// </summary>
    private static void ValidatePtrIpv4PrefixLength(int? prefixLength)
    {
        if (prefixLength is int value && (value < 24 || value > 30))
            throw new ValidationException(
                $"'{value}' is not a valid PTR IPv4 prefix length -- it must be between 24 and 30 inclusive."
            );
    }

    /// <summary>
    ///     This method checks an NSEC3 iteration count: 0 to <see cref="MaximumNsec3Iterations" />.
    /// </summary>
    private static void ValidateNsec3Iterations(int iterations)
    {
        if (iterations > MaximumNsec3Iterations)
            throw new ValidationException(
                $"'{iterations}' is not a valid NSEC3 iteration count -- it must be between 0 and {MaximumNsec3Iterations}; RFC 9276 recommends 0."
            );
    }

    /// <summary>
    ///     This method checks a PTR IPv6 reverse-zone prefix length: <see langword="null" /> or a
    ///     multiple of 4 from 16 to 124 inclusive. Each <c>ip6.arpa</c> label is one hex nibble
    ///     (RFC 3596), so only multiples of 4 map to whole labels.
    /// </summary>
    private static void ValidatePtrIpv6PrefixLength(int? prefixLength)
    {
        if (prefixLength is int value && (value % 4 != 0 || value < 16 || value > 124))
            throw new ValidationException(
                $"'{value}' is not a valid PTR IPv6 prefix length -- it must be a multiple of 4 between 16 and 124 inclusive."
            );
    }

    /// <summary>
    ///     This method rejects a TSIG key name that names a cluster key. A key clustering created
    ///     never signs or verifies zone transfers or updates (<c>TsigService</c> treats it as
    ///     unknown), so a zone pointing at one could never transfer. A name that matches no key
    ///     is allowed, because a zone may be set up before its key.
    /// </summary>
    /// <exception cref="ValidationException">The name is a cluster key's.</exception>
    private async Task ValidateTsigKeyNameAsync(string tsigKeyName, CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(tsigKeyName))
            return;

        // Key names are stored in lowercase, so look that spelling up first (the lookup
        // TsigService makes), then the text as given for a row stored before the rule.
        string exact = tsigKeyName.TrimEnd('.');
        TsigKeyEntity key =
            await tsigKeyRepository.FindByNameAsync(exact.ToLowerInvariant(), stoppingToken)
            ?? await tsigKeyRepository.FindByNameAsync(exact, stoppingToken);

        if (key is { ClusterNodeId: not null } or { ClusterInviteExpiresAtUtc: not null })
            throw new ValidationException(
                $"'{tsigKeyName}' is a cluster key, managed by clustering; choose a TSIG key created for zone transfers."
            );
    }

    /// <summary>
    ///     This method reads a merge-patch JSON array of strings; <c>null</c> reads as an empty
    ///     list.
    /// </summary>
    private static List<string> ReadStringList(JsonElement element) =>
        element.ValueKind == JsonValueKind.Null
            ? []
            : [.. element.EnumerateArray().Select(item => item.GetString())];

    /// <summary>
    ///     This method validates and canonicalizes a zone's list of bound TSIG key names
    ///     (<c>updateTsigKeyNames</c> or <c>transferTsigKeyNames</c>). Each name must parse as a
    ///     DNS name and must not name a cluster key (same rule as <c>tsigKeyName</c>, which
    ///     <see cref="ValidateTsigKeyNameAsync" /> applies). A name that matches no key is
    ///     accepted, because a zone may be set up before its key. Names are stored lowercase
    ///     without a trailing dot, as TSIG key names are, and duplicates are dropped.
    /// </summary>
    /// <exception cref="ValidationException">A name is invalid or is a cluster key's.</exception>
    private async Task<List<string>> NormalizeBoundKeyNamesAsync(
        IReadOnlyList<string> keyNames,
        string fieldName,
        CancellationToken stoppingToken
    )
    {
        List<string> normalized = [];

        foreach (string keyName in keyNames ?? [])
        {
            if (
                !DnsName.TryParse(keyName, out DnsName parsed) || string.IsNullOrWhiteSpace(keyName)
            )
                throw new ValidationException(
                    $"'{keyName}' in {fieldName} is not a valid TSIG key name."
                );

            string canonical = parsed.ToCanonicalLower().ToString().TrimEnd('.');
            await ValidateTsigKeyNameAsync(canonical, stoppingToken);

            if (!normalized.Contains(canonical))
                normalized.Add(canonical);
        }

        return normalized;
    }

    private static List<string> NormalizePrincipalPatterns(
        IReadOnlyList<string> patterns,
        string fieldName
    )
    {
        List<string> normalized = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string pattern in patterns ?? [])
        {
            // Use the configured spelling as-is because Kerberos principal names are case-sensitive.
            if (string.IsNullOrWhiteSpace(pattern) || pattern.Any(char.IsControl))
                throw new ValidationException(
                    $"'{fieldName}' requires nonempty principal patterns without control characters."
                );
            if (seen.Add(pattern))
                normalized.Add(pattern);
        }

        return normalized;
    }

    private static List<string> NormalizeUnsignedUpdateNetworks(IReadOnlyList<string> networks)
    {
        List<string> normalized = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string entry in networks ?? [])
        {
            string value = entry?.Trim();
            // A scope index refers to a local interface and cannot constrain the client ACL.
            if (
                string.IsNullOrEmpty(value)
                || value.Contains('%')
                || !IPNetwork.TryParse(value, out IPNetwork network)
            )
                throw new ValidationException(
                    "'unsignedUpdateNetworks' requires IPv4 or IPv6 CIDR networks."
                );
            string canonical = network.ToString();
            if (seen.Add(canonical))
                normalized.Add(canonical);
        }

        return normalized;
    }

    private async Task ValidateAnswerPolicySettingsAsync(
        ZoneEntity zone,
        CancellationToken stoppingToken
    )
    {
        if (
            (zone.Type != ZoneTypeEnum.Primary || zone.IsDnssecSigned)
            && await recordRepository.AnyWithAnswerPolicyAsync(zone.Id, stoppingToken)
        )
            throw new ValidationException(
                "Clear answer policies on this zone's records before enabling DNSSEC or changing the zone type."
            );
    }

    private static bool UsesForwarderAddresses(ZoneTypeEnum type) =>
        type is ZoneTypeEnum.Forwarder or ZoneTypeEnum.SecondaryForwarder;

    private void ValidateForwarderAddresses(ZoneTypeEnum type, IReadOnlyList<string> addresses)
    {
        if (!forwardingProxy.Enabled || !UsesForwarderAddresses(type) || addresses is null)
            return;

        for (int index = 0; index < addresses.Count; index++)
        {
            try
            {
                forwardingProxy.EnsureSupported(definitionParser.Parse(addresses[index]));
            }
            catch (FormatException exception)
            {
                throw new ValidationException(
                    $"'forwarderAddresses' entry {index + 1} cannot be used with the configured proxy. {exception.Message}"
                );
            }
        }
    }

    /// <summary>
    ///     Copies a write request onto a zone entity. A missing <c>cloudSyncInterval</c> defaults
    ///     to five minutes. An omitted GSS-TSIG, unsigned update policy or aging field keeps its value.
    /// </summary>
    private void ApplyWrite(
        ZoneEntity zone,
        ZoneWriteRequest request,
        List<string> updateTsigKeyNames,
        List<string> transferTsigKeyNames
    )
    {
        ValidateForwarderAddresses(request.Type, request.ForwarderAddresses);
        zone.Name = request.Name;
        zone.Type = request.Type;
        zone.IsDnssecSigned = request.IsDnssecSigned;
        zone.AnameTarget = ValidateAnameTarget(
            request.AnameTarget,
            request.Name,
            request.Type,
            request.IsDnssecSigned
        );
        zone.DnssecAlgorithm = request.DnssecAlgorithm;
        zone.DenialOfExistenceMode = request.DenialOfExistenceMode;
        zone.Nsec3Iterations = request.Nsec3Iterations;
        zone.Nsec3SaltHex = request.Nsec3SaltHex;
        zone.IsDisabled = request.IsDisabled;
        zone.PrimaryServerAddresses = [.. request.PrimaryServerAddresses ?? []];
        zone.ForwarderAddresses = [.. request.ForwarderAddresses ?? []];
        zone.NotifyAddresses = [.. request.NotifyAddresses ?? []];
        zone.TsigKeyName = request.TsigKeyName;
        zone.DynamicUpdateEnabled = request.DynamicUpdateEnabled;
        zone.UpdateTsigKeyNames = updateTsigKeyNames;

        // Clients may replace other zone settings without knowing these policy fields.
        if (request.GssUpdateEnabled is bool gssUpdateEnabled)
            zone.GssUpdateEnabled = gssUpdateEnabled;
        if (request.GssUpdatePrincipals is not null)
            zone.GssUpdatePrincipals = NormalizePrincipalPatterns(
                request.GssUpdatePrincipals,
                "gssUpdatePrincipals"
            );
        if (request.GssUpdateProxyPrincipals is not null)
            zone.GssUpdateProxyPrincipals = NormalizePrincipalPatterns(
                request.GssUpdateProxyPrincipals,
                "gssUpdateProxyPrincipals"
            );
        if (request.UnsignedUpdateNetworks is not null)
            zone.UnsignedUpdateNetworks = NormalizeUnsignedUpdateNetworks(
                request.UnsignedUpdateNetworks
            );

        if (request.AgingEnabled is bool agingEnabled)
            zone.AgingEnabled = agingEnabled;
        if (request.AgingNoRefreshInterval is TimeSpan noRefreshInterval)
            zone.AgingNoRefreshInterval = ValidateAgingInterval(
                noRefreshInterval,
                "agingNoRefreshInterval"
            );
        if (request.AgingRefreshInterval is TimeSpan refreshInterval)
            zone.AgingRefreshInterval = ValidateAgingInterval(
                refreshInterval,
                "agingRefreshInterval"
            );

        zone.TransferTsigKeyNames = transferTsigKeyNames;
        zone.Comments = request.Comments;
        zone.CloudProviderCredentialId = request.CloudProviderCredentialId;
        zone.CloudProviderZoneId = request.CloudProviderZoneId;
        zone.CloudSyncInterval = request.CloudSyncInterval ?? TimeSpan.FromMinutes(5);
        zone.AutoManageCaaRecords = request.AutoManageCaaRecords;
        zone.CaaIssuerDomain = request.CaaIssuerDomain;
        zone.AutoManagePtrRecords = request.AutoManagePtrRecords;
        zone.PtrIpv4PrefixLength = request.PtrIpv4PrefixLength;
        zone.PtrIpv6PrefixLength = request.PtrIpv6PrefixLength;
        zone.TransferTransport = request.TransferTransport;
        zone.ValidateDnssec = request.ValidateDnssec;
    }

    private static string ValidateAnameTarget(
        string target,
        string zoneName,
        ZoneTypeEnum zoneType,
        bool isDnssecSigned
    )
    {
        if (target is null)
            return null;

        if (zoneType != ZoneTypeEnum.Primary || isDnssecSigned)
            throw new ValidationException("'anameTarget' requires an unsigned Primary zone.");

        if (!AnameTarget.TryNormalize(target, zoneName, out string normalized))
            throw new ValidationException(
                "'anameTarget' must be a valid fully qualified DNS name distinct from the zone apex."
            );

        return normalized;
    }

    private static TimeSpan ValidateAgingInterval(TimeSpan interval, string fieldName)
    {
        if (interval < MinimumAgingInterval || interval > MaximumAgingInterval)
            throw new ValidationException(
                $"'{fieldName}' must be positive and no longer than 3650 days."
            );

        return interval;
    }

    /// <summary>
    ///     This method converts a zone entity to its API representation. The served-unsigned flag
    ///     is read from this node's signing cache: a Primary or CloudPrimary zone that is enabled
    ///     and marked signed but has no signed data cached is served unsigned (no key can sign
    ///     it, or the cache has not signed it yet after a change).
    /// </summary>
    private ZoneDetail ToDetail(ZoneEntity zone) =>
        new(
            zone.Id,
            zone.Name,
            zone.Type,
            zone.IsDnssecSigned,
            zone.DnssecAlgorithm,
            zone.DenialOfExistenceMode,
            zone.Nsec3Iterations,
            zone.Nsec3SaltHex,
            zone.IsDisabled,
            zone.PrimaryServerAddresses,
            zone.ForwarderAddresses,
            zone.NotifyAddresses,
            zone.TsigKeyName,
            zone.DynamicUpdateEnabled,
            zone.UpdateTsigKeyNames,
            zone.TransferTsigKeyNames,
            zone.Comments,
            zone.CloudProviderCredentialId,
            zone.CloudProviderZoneId,
            zone.CloudSyncInterval,
            zone.AutoManageCaaRecords,
            zone.CaaIssuerDomain,
            zone.AutoManagePtrRecords,
            zone.PtrIpv4PrefixLength,
            zone.PtrIpv6PrefixLength,
            zone.CreatedAtUtc,
            zone.UpdatedAtUtc,
            zone.TransferTransport,
            Access.VisibleReference(zone.MemberOfCatalogZoneId),
            zone.ValidateDnssec,
            zone
                is {
                    IsDnssecSigned: true,
                    IsDisabled: false,
                    Type: ZoneTypeEnum.Primary or ZoneTypeEnum.CloudPrimary,
                }
                && signedZoneCache.GetSignedData(zone.Id) is null,
            zone.GssUpdateEnabled,
            zone.GssUpdatePrincipals,
            zone.GssUpdateProxyPrincipals,
            zone.UnsignedUpdateNetworks,
            zone.AgingEnabled,
            zone.AgingNoRefreshInterval,
            zone.AgingRefreshInterval,
            zone.AnameTarget
        );
}
