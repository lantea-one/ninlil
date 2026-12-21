using Microsoft.AspNetCore.Mvc;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Web.Examples.DhcpReservations;
using Ninlil.Web.Models;
using Ninlil.Web.Routing;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     This controller manages the static reservations of one DHCP scope, nested under it at
///     <c>/api/dhcp-scopes/{scopeId}/reservations</c>. Reads need <c>dhcpscopes:read</c> and
///     changes need <c>dhcpscopes:write</c>, as for <see cref="DhcpScopesController" />.
///     <para>
///         <b>Address scopes only.</b> RFC 9915 has no form for reserving a delegated prefix; a
///         reservation is always one fixed address. <see cref="Create" /> and
///         <see cref="Replace" /> therefore return 400 for a
///         <c>PrefixDelegation</c> scope rather than accept a
///         reservation the server could not honor.
///     </para>
/// </summary>
/// <param name="scopeRepository">Confirms the scope exists and supplies its <see cref="DhcpScopeEntity.Kind" />.</param>
/// <param name="reservationRepository">Reads and writes reservations.</param>
/// <param name="unitOfWork">Commits staged changes.</param>
[ApiController]
[Route("api/dhcp-scopes/{scopeId:guid}/reservations")]
public class DhcpReservationsController(
    IDhcpScopeRepository scopeRepository,
    IDhcpReservationRepository reservationRepository,
    IUnitOfWork unitOfWork
) : ControllerBase
{
    /// <summary>
    ///     This action lists a scope's reservations, one page at a time. Returns 404 for an unknown
    ///     scope. Requires <c>dhcpscopes:read</c>.
    /// </summary>
    [HttpGet]
    [ReadFromReplica]
    [RequirePermission("dhcpscopes:read")]
    [SwaggerResponseExample(
        StatusCodes.Status200OK,
        typeof(DhcpReservationDetailPagedResultExample)
    )]
    public async Task<ActionResult<PagedResult<DhcpReservationDetail>>> List(
        Guid scopeId,
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    )
    {
        if (await scopeRepository.GetByIdAsync(scopeId, stoppingToken) is null)
            throw new NotFoundException("DhcpScope", scopeId.ToString());

        (int skip, int take) = (pagination ?? new PaginationQuery()).Normalize();

        IReadOnlyList<DhcpReservationEntity> reservations =
            await reservationRepository.SearchByScopeIdAsync(scopeId, skip, take, stoppingToken);
        int totalCount = await reservationRepository.CountByScopeIdAsync(scopeId, stoppingToken);

        return Ok(
            new PagedResult<DhcpReservationDetail>(
                [.. reservations.Select(DhcpReservationWriter.ToDetail)],
                skip,
                take,
                totalCount
            )
        );
    }

    /// <summary>
    ///     This action returns one reservation. Returns 404 when it does not exist or belongs to
    ///     another scope. Requires <c>dhcpscopes:read</c>.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ReadFromReplica]
    [RequirePermission("dhcpscopes:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DhcpReservationDetailExample))]
    public async Task<ActionResult<DhcpReservationDetail>> Get(
        Guid scopeId,
        Guid id,
        CancellationToken stoppingToken
    )
    {
        DhcpReservationEntity reservation = await reservationRepository.GetByIdAsync(
            id,
            stoppingToken
        );
        if (reservation is null || reservation.ScopeId != scopeId)
            throw new NotFoundException("DhcpReservation", id.ToString());

        return Ok(DhcpReservationWriter.ToDetail(reservation));
    }

    /// <summary>
    ///     This action adds a static reservation to a scope. Returns 400 for a prefix-delegation
    ///     scope, a missing or malformed client identifier, an invalid IP address or one of the
    ///     wrong family; 404 for an unknown scope; and 409 when the client identifier or the address is already reserved
    ///     in this scope (both are unique per scope, as for leases). The
    ///     identifier is accepted as <c>aa:bb:cc:dd:ee:ff</c>, <c>aa-bb-cc-dd-ee-ff</c>,
    ///     <c>aabb.ccdd.eeff</c> or <c>aabbccddeeff</c> (up to 85 bytes) and is stored and
    ///     returned as <c>aa:bb:cc:dd:ee:ff</c>; the address is stored and returned in canonical
    ///     form, so duplicates are found whatever the spelling. The address must be of the
    ///     scope's family (400 otherwise); it is not checked against the scope's range. Requires <c>dhcpscopes:write</c>.
    /// </summary>
    [HttpPost]
    [RequirePermission("dhcpscopes:write")]
    [SwaggerRequestExample(
        typeof(DhcpReservationWriteRequest),
        typeof(DhcpReservationWriteRequestExample)
    )]
    [SwaggerResponseExample(StatusCodes.Status201Created, typeof(DhcpReservationDetailExample))]
    public async Task<ActionResult<DhcpReservationDetail>> Create(
        Guid scopeId,
        DhcpReservationWriteRequest request,
        CancellationToken stoppingToken
    )
    {
        DhcpScopeEntity scope = await scopeRepository.GetByIdAsync(scopeId, stoppingToken);
        if (scope is null)
            throw new NotFoundException("DhcpScope", scopeId.ToString());

        DhcpReservationEntity reservation = await DhcpReservationWriter.CreateAsync(
            scope,
            request,
            reservationRepository,
            unitOfWork,
            stoppingToken
        );

        return CreatedAtAction(
            nameof(Get),
            new { scopeId, id = reservation.Id },
            DhcpReservationWriter.ToDetail(reservation)
        );
    }

    /// <summary>
    ///     This action replaces a reservation's fields, keeping its id and scope. Validation and
    ///     errors are as for <see cref="Create" />. Requires <c>dhcpscopes:write</c>.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission("dhcpscopes:write")]
    [SwaggerRequestExample(
        typeof(DhcpReservationWriteRequest),
        typeof(DhcpReservationWriteRequestExample)
    )]
    public async Task<IActionResult> Replace(
        Guid scopeId,
        Guid id,
        DhcpReservationWriteRequest request,
        CancellationToken stoppingToken
    )
    {
        DhcpReservationEntity reservation = await reservationRepository.GetByIdAsync(
            id,
            stoppingToken
        );
        if (reservation is null || reservation.ScopeId != scopeId)
            throw new NotFoundException("DhcpReservation", id.ToString());

        DhcpScopeEntity scope = await scopeRepository.GetByIdAsync(scopeId, stoppingToken);
        if (scope is not null && scope.Kind == DhcpScopeKindEnum.PrefixDelegation)
            throw new ValidationException(
                "A reservation cannot be updated against a 'PrefixDelegation' scope -- RFC 9915 "
                    + "defines no delegated-prefix reservation shape of its own."
            );

        if (
            !DhcpReservationWriter.TryValidate(
                request,
                scope,
                out string clientIdentifier,
                out string ipAddress,
                out string error
            )
        )
            throw new ValidationException(error);

        DhcpReservationEntity existingByClient =
            await reservationRepository.FindByClientIdentifierAsync(
                scopeId,
                clientIdentifier,
                stoppingToken
            );
        if (existingByClient is not null && existingByClient.Id != id)
            throw new ConflictException(
                $"Client '{clientIdentifier}' already has a reservation in this scope."
            );

        DhcpReservationEntity existingByAddress = await reservationRepository.FindByIpAddressAsync(
            scopeId,
            ipAddress,
            stoppingToken
        );
        if (existingByAddress is not null && existingByAddress.Id != id)
            throw new ConflictException(
                $"Address '{ipAddress}' is already reserved in this scope."
            );

        reservation.ClientIdentifier = clientIdentifier;
        reservation.IpAddress = ipAddress;
        reservation.HostName = request.HostName;
        reservation.IsDisabled = request.IsDisabled;
        reservation.Comments = request.Comments;
        reservation.UpdatedAtUtc = DateTimeOffset.UtcNow;

        reservationRepository.Update(reservation);
        await unitOfWork.SaveChangesAsync(stoppingToken);

        return NoContent();
    }

    /// <summary>
    ///     This action removes a reservation from the scope. Returns 404 when it does not exist or
    ///     belongs to another scope. Requires <c>dhcpscopes:write</c>.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission("dhcpscopes:write")]
    public async Task<IActionResult> Delete(Guid scopeId, Guid id, CancellationToken stoppingToken)
    {
        DhcpReservationEntity reservation = await reservationRepository.GetByIdAsync(
            id,
            stoppingToken
        );
        if (reservation is null || reservation.ScopeId != scopeId)
            throw new NotFoundException("DhcpReservation", id.ToString());

        reservationRepository.Remove(reservation);
        await unitOfWork.SaveChangesAsync(stoppingToken);

        return NoContent();
    }
}
