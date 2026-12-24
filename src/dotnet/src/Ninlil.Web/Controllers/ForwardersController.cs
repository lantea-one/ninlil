using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Cluster.Options;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Forwarding;
using Ninlil.Web.Examples.Forwarders;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Routing;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     This controller manages global and scoped upstream forwarders
///     (<see cref="DnsForwarderEntity" />) that <c>ForwarderQueryResolver</c> in
///     <c>Server.Forwarding</c> tries before falling back to iterative resolution in
///     <c>Server.Recursive</c>. These are not the per-zone <c>forwarderAddresses</c> of a
///     <c>Forwarder</c> zone, which <see cref="ZonesController" /> manages.
///     Reads need <c>forwarders:read</c> and changes need <c>forwarders:write</c>.
///     The forwarder snapshot expires on a saved change. Client and group IDs are local
///     to this node, so cluster sync distributes only global definitions.
/// </summary>
/// <param name="forwarderRepository">Reads and writes forwarders.</param>
/// <param name="unitOfWork">Commits staged changes.</param>
/// <param name="definitionParser">
///     Validates the syntax of a <c>definitionString</c> before it is saved. The parser never
///     queries DNS, so a host name that does not resolve is saved; <c>ForwarderEndpointCache</c>
///     resolves it in the background unless a proxy handles resolution.
/// </param>
/// <param name="forwardingProxy">Checks whether the configured proxy can carry each new definition.</param>
/// <param name="logger">Records a stored definition that unexpectedly fails to parse.</param>
/// <param name="eventPublisher">
///     Publishes each change for brokers and cluster sync.
/// </param>
/// <param name="clusterOptions">
///     Supplies this node's cluster node id, stamped onto
///     <c>DnsForwarderEntity.OriginatingNodeId</c> on every create and update.
/// </param>
/// <param name="clients">Checks newly assigned client identifiers.</param>
/// <param name="groups">Checks newly assigned group identifiers.</param>
[ApiController]
[Route("api/forwarders")]
public class ForwardersController(
    IDnsForwarderRepository forwarderRepository,
    IUnitOfWork unitOfWork,
    IUpstreamForwarderDefinitionParser definitionParser,
    ForwardingProxy forwardingProxy,
    ILogger<ForwardersController> logger,
    IDnsServerEventPublisher eventPublisher,
    IOptionsMonitor<ClusterOptions> clusterOptions,
    IDnsClientRepository clients,
    IDnsClientGroupRepository groups
) : ControllerBase
{
    /// <summary>
    ///     This action lists global and scoped forwarders, one page at a time, each with the protocol
    ///     parsed from its definition. Requires <c>forwarders:read</c>.
    /// </summary>
    [HttpGet]
    [ReadFromReplica]
    [RequirePermission("forwarders:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ForwarderDetailPagedResultExample))]
    public async Task<ActionResult<PagedResult<ForwarderDetail>>> List(
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    )
    {
        (int skip, int take) = (pagination ?? new PaginationQuery()).Normalize();

        // The page and the total count are both computed by the storage engine (ORDER
        // BY/OFFSET/LIMIT or the MongoDB equivalent), not by loading every forwarder into memory.
        IReadOnlyList<DnsForwarderEntity> forwarders = await forwarderRepository.SearchAsync(
            skip,
            take,
            stoppingToken
        );
        int totalCount = await forwarderRepository.CountAsync(stoppingToken);

        return Ok(
            new PagedResult<ForwarderDetail>(
                [.. forwarders.Select(ToDetail)],
                skip,
                take,
                totalCount
            )
        );
    }

    /// <summary>
    ///     This action returns one forwarder. Returns 404 for an unknown id. Requires
    ///     <c>forwarders:read</c>.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ReadFromReplica]
    [RequirePermission("forwarders:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ForwarderDetailExample))]
    public async Task<ActionResult<ForwarderDetail>> Get(Guid id, CancellationToken stoppingToken)
    {
        DnsForwarderEntity forwarder = await forwarderRepository.GetByIdAsync(id, stoppingToken);
        if (forwarder is null)
            throw new NotFoundException("Forwarder", id.ToString());

        return Ok(ToDetail(forwarder));
    }

    /// <summary>
    ///     This action creates a forwarder. Specify at most one existing client or group.
    ///     Returns 400 for an invalid scope, a missing name or a
    ///     definition string whose syntax the forwarder parser rejects, and 409 when the name is
    ///     taken. A host name is not looked up when the forwarder is saved, so one that does not
    ///     resolve is accepted. Requires <c>forwarders:write</c>.
    /// </summary>
    [HttpPost]
    [RequirePermission("forwarders:write")]
    [SwaggerRequestExample(typeof(ForwarderWriteRequest), typeof(ForwarderWriteRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status201Created, typeof(ForwarderDetailExample))]
    public async Task<ActionResult<ForwarderDetail>> Create(
        ForwarderWriteRequest request,
        CancellationToken stoppingToken
    )
    {
        if (string.IsNullOrWhiteSpace(request?.Name))
            throw new ValidationException("'name' is required.");

        if (await FindByNameAsync(request.Name, stoppingToken) is not null)
            throw new ConflictException($"A forwarder named '{request.Name}' already exists.");

        if (!TryValidateDefinitionString(request.DefinitionString, out string definitionError))
            throw new ValidationException(definitionError);

        await ValidateScopeAsync(request.ClientId, request.ClientGroupId, null, stoppingToken);
        DnsForwarderEntity forwarder = new()
        {
            Id = Guid.NewGuid(),
            ClientId = request.ClientId,
            ClientGroupId = request.ClientGroupId,
            Name = request.Name,
            DefinitionString = request.DefinitionString,
            SortOrder = request.SortOrder,
            IsDisabled = request.IsDisabled,
            Comments = request.Comments,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            OriginatingNodeId = clusterOptions.CurrentValue.NodeId,
        };

        await forwarderRepository.AddAsync(forwarder, stoppingToken);
        await unitOfWork.SaveChangesAsync(stoppingToken);

        PublishChange(forwarder, wasGlobal: false);

        return CreatedAtAction(nameof(Get), new { id = forwarder.Id }, ToDetail(forwarder));
    }

    /// <summary>
    ///     This action replaces a forwarder's fields. Omitting both IDs makes it global. Validation and errors are as for
    ///     <see cref="Create" />, plus 404 for an unknown id. Requires <c>forwarders:write</c>.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission("forwarders:write")]
    [SwaggerRequestExample(typeof(ForwarderWriteRequest), typeof(ForwarderWriteRequestExample))]
    public async Task<IActionResult> Replace(
        Guid id,
        ForwarderWriteRequest request,
        CancellationToken stoppingToken
    )
    {
        DnsForwarderEntity forwarder = await forwarderRepository.GetByIdAsync(id, stoppingToken);
        if (forwarder is null)
            throw new NotFoundException("Forwarder", id.ToString());

        if (string.IsNullOrWhiteSpace(request?.Name))
            throw new ValidationException("'name' is required.");

        DnsForwarderEntity existingByName = await FindByNameAsync(request.Name, stoppingToken);
        if (existingByName is not null && existingByName.Id != id)
            throw new ConflictException($"A forwarder named '{request.Name}' already exists.");

        if (!TryValidateDefinitionString(request.DefinitionString, out string definitionError))
            throw new ValidationException(definitionError);

        bool wasGlobal = !IsScoped(forwarder);
        await ValidateScopeAsync(request.ClientId, request.ClientGroupId, forwarder, stoppingToken);
        forwarder.ClientId = request.ClientId;
        forwarder.ClientGroupId = request.ClientGroupId;
        forwarder.Name = request.Name;
        forwarder.DefinitionString = request.DefinitionString;
        forwarder.SortOrder = request.SortOrder;
        forwarder.IsDisabled = request.IsDisabled;
        forwarder.Comments = request.Comments;
        forwarder.UpdatedAtUtc = DateTimeOffset.UtcNow;
        forwarder.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;

        forwarderRepository.Update(forwarder);
        await unitOfWork.SaveChangesAsync(stoppingToken);

        PublishChange(forwarder, wasGlobal);

        return NoContent();
    }

    /// <summary>
    ///     This action updates a forwarder as an RFC 7396 merge patch: an absent field is
    ///     unchanged, a JSON <c>null</c> clears comments or a scope ID. To switch scope,
    ///     clear the old ID and set the new ID in the same patch.
    ///     Validation and errors are as for <see cref="Replace" />. Requires
    ///     <c>forwarders:write</c>.
    /// </summary>
    [HttpPatch("{id:guid}")]
    [RequirePermission("forwarders:write")]
    [SwaggerRequestExample(typeof(JsonElement), typeof(ForwarderPatchRequestExample))]
    public async Task<IActionResult> Patch(
        Guid id,
        [FromBody] JsonElement patch,
        CancellationToken stoppingToken
    )
    {
        DnsForwarderEntity forwarder = await forwarderRepository.GetByIdAsync(id, stoppingToken);
        if (forwarder is null)
            throw new NotFoundException("Forwarder", id.ToString());

        bool wasGlobal = !IsScoped(forwarder);
        Guid? clientId = PatchScope(patch, "clientId", forwarder.ClientId);
        Guid? groupId = PatchScope(patch, "clientGroupId", forwarder.ClientGroupId);
        await ValidateScopeAsync(clientId, groupId, forwarder, stoppingToken);

        if (patch.TryGetMergePatchField("name", out JsonElement name))
        {
            string newName = name.GetString();
            if (string.IsNullOrWhiteSpace(newName))
                throw new ValidationException("'name' must not be empty.");

            DnsForwarderEntity existingByName = await FindByNameAsync(newName, stoppingToken);
            if (existingByName is not null && existingByName.Id != id)
                throw new ConflictException($"A forwarder named '{newName}' already exists.");

            forwarder.Name = newName;
        }

        if (
            patch.TryGetMergePatchField("definitionString", out JsonElement definitionStringElement)
        )
        {
            string newDefinitionString = definitionStringElement.GetString();
            if (!TryValidateDefinitionString(newDefinitionString, out string definitionError))
                throw new ValidationException(definitionError);

            forwarder.DefinitionString = newDefinitionString;
        }

        forwarder.ClientId = clientId;
        forwarder.ClientGroupId = groupId;

        if (patch.TryGetMergePatchField("sortOrder", out JsonElement sortOrder))
            forwarder.SortOrder = sortOrder.GetInt32();

        if (patch.TryGetMergePatchField("isDisabled", out JsonElement isDisabled))
            forwarder.IsDisabled = isDisabled.GetBoolean();

        if (patch.TryGetMergePatchField("comments", out JsonElement comments))
            forwarder.Comments =
                comments.ValueKind == JsonValueKind.Null ? null : comments.GetString();

        forwarder.UpdatedAtUtc = DateTimeOffset.UtcNow;
        forwarder.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
        forwarderRepository.Update(forwarder);
        await unitOfWork.SaveChangesAsync(stoppingToken);

        PublishChange(forwarder, wasGlobal);

        return NoContent();
    }

    /// <summary>
    ///     This action deletes a forwarder. Nothing refers to a forwarder by id (the set is read
    ///     whole on every query), so nothing needs checking or cleaning up first. Returns 404 for
    ///     an unknown id. Requires <c>forwarders:write</c>.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission("forwarders:write")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken stoppingToken)
    {
        DnsForwarderEntity forwarder = await forwarderRepository.GetByIdAsync(id, stoppingToken);
        if (forwarder is null)
            throw new NotFoundException("Forwarder", id.ToString());

        forwarderRepository.Remove(forwarder);
        await unitOfWork.SaveChangesAsync(stoppingToken);

        eventPublisher.Publish(
            new DnsForwarderChangedEvent(
                DateTimeOffset.UtcNow,
                id,
                IsDeleted: true,
                IsScoped: IsScoped(forwarder)
            )
        );

        return NoContent();
    }

    private static bool IsScoped(DnsForwarderEntity row) =>
        row.ClientId.HasValue || row.ClientGroupId.HasValue;

    private void PublishChange(DnsForwarderEntity row, bool wasGlobal) =>
        eventPublisher.Publish(
            new DnsForwarderChangedEvent(
                row.UpdatedAtUtc ?? row.CreatedAtUtc,
                row.Id,
                IsScoped: IsScoped(row),
                WasGlobal: wasGlobal
            )
        );

    private static Guid? PatchScope(JsonElement patch, string name, Guid? current)
    {
        if (!patch.TryGetMergePatchField(name, out JsonElement value))
            return current;
        if (value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out Guid id))
            throw new ValidationException($"'{name}' must be a UUID or null.");
        return id;
    }

    private async Task ValidateScopeAsync(
        Guid? clientId,
        Guid? groupId,
        DnsForwarderEntity current,
        CancellationToken stoppingToken
    )
    {
        if (clientId.HasValue && groupId.HasValue)
            throw new ValidationException("Specify only one of 'clientId' and 'clientGroupId'.");

        // Keep an orphaned assignment inert. Editing its comments or disabling it must
        // still work without forcing the operator to make the row global.
        if (
            clientId is Guid client
            && client != current?.ClientId
            && await clients.GetByIdAsync(client, stoppingToken) is null
        )
            throw new ValidationException("'clientId' must name an existing client.");
        if (
            groupId is Guid group
            && group != current?.ClientGroupId
            && await groups.GetByIdAsync(group, stoppingToken) is null
        )
            throw new ValidationException("'clientGroupId' must name an existing client group.");
    }

    /// <summary>
    ///     This method finds a forwarder by exact name. <see cref="IDnsForwarderRepository" /> has
    ///     no <c>FindByNameAsync</c> (unlike <c>ITsigKeyRepository</c>), so it filters through
    ///     <see cref="IRepository{TEntity}.ListAsync" />.
    /// </summary>
    private async Task<DnsForwarderEntity> FindByNameAsync(
        string name,
        CancellationToken stoppingToken
    )
    {
        IReadOnlyList<DnsForwarderEntity> matches = await forwarderRepository.ListAsync(
            forwarder => forwarder.Name == name,
            stoppingToken
        );
        return matches.FirstOrDefault();
    }

    /// <summary>
    ///     This method checks a definition string with
    ///     <see cref="IUpstreamForwarderDefinitionParser" /> (which hands <c>sdns://</c> stamps to
    ///     <c>DnsCryptStampParser</c>) and the configured proxy policy. These checks never query
    ///     DNS. A definition that the resolver would skip with a warning is rejected with a 400.
    /// </summary>
    private bool TryValidateDefinitionString(string definitionString, out string error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(definitionString))
        {
            error = "'definitionString' is required.";
            return false;
        }

        try
        {
            forwardingProxy.EnsureSupported(definitionParser.Parse(definitionString));
            return true;
        }
        catch (FormatException exception)
        {
            error =
                $"'{definitionString}' is not a valid forwarder definition: {exception.Message}";
            return false;
        }
    }

    /// <summary>
    ///     This method converts a forwarder entity to its API representation, parsing the
    ///     definition string to fill in <c>ForwarderDetail.protocol</c>. A string saved
    ///     through this controller always parses; for a row written another way (cluster sync, for
    ///     example) the protocol is left <see langword="null" /> and a warning logged, so a read
    ///     never fails.
    /// </summary>
    private ForwarderDetail ToDetail(DnsForwarderEntity forwarder)
    {
        UpstreamForwarderProtocolEnum? protocol = null;

        try
        {
            protocol = definitionParser.Parse(forwarder.DefinitionString).Protocol;
        }
        catch (FormatException exception)
        {
            logger.LogWarning(
                exception,
                "Forwarder '{Name}' ({Id}) carries an unparseable definition string.",
                forwarder.Name,
                forwarder.Id
            );
        }

        return new ForwarderDetail(
            forwarder.Id,
            forwarder.Name,
            forwarder.DefinitionString,
            protocol,
            forwarder.SortOrder,
            forwarder.IsDisabled,
            forwarder.Comments,
            forwarder.CreatedAtUtc,
            forwarder.UpdatedAtUtc,
            forwarder.OriginatingNodeId,
            forwarder.ClientId,
            forwarder.ClientGroupId
        );
    }
}
