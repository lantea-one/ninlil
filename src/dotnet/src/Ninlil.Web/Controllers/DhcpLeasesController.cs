using Microsoft.AspNetCore.Mvc;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dhcp.Server.Core.Administration;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Web.Examples.DhcpLeases;
using Ninlil.Web.Examples.DhcpReservations;
using Ninlil.Web.Models;
using Ninlil.Web.Routing;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Reports DHCP leases and lets operators release a lease or reserve its address.
///     Reads need <c>dhcpleases:read</c>, <see cref="Release" /> needs
///     <c>dhcpleases:manage</c>, and <see cref="Reserve" /> needs <c>dhcpscopes:write</c>.
///     <para>
///         <b>One list for all scopes, optionally narrowed.</b> A lease
///         (<see cref="LeaseEntity" />) refers to its scope by id
///         (<see cref="LeaseEntity.ScopeId" />) and an all-scopes lease table is the usual "what
///         is my network doing" view, so instead of nesting under
///         <c>/api/dhcp-scopes/{scopeId}</c> like <see cref="DhcpReservationsController" />,
///         <see cref="List" /> is top-level and takes an optional <c>scopeId</c> for
///         <see cref="ILeaseRepository.SearchByScopeIdAsync" />. The <c>scopeName</c> a lease
///         reports is its display copy of the scope's name.
///     </para>
/// </summary>
/// <param name="leaseRepository">Reads leases.</param>
/// <param name="scopeRepository">Resolves scopes for filtering and creating reservations.</param>
/// <param name="leaseAdministrationService">
///     Performs the force-release for <see cref="Release" />, with the same change and the same
///     <c>DhcpLeaseChangedEvent</c> as a release sent by the client.
/// </param>
/// <param name="reservationRepository">Reads existing reservations and stages new ones.</param>
/// <param name="unitOfWork">Commits a new reservation.</param>
[ApiController]
[Route("api/dhcp-leases")]
public class DhcpLeasesController(
    ILeaseRepository leaseRepository,
    IDhcpScopeRepository scopeRepository,
    IDhcpLeaseAdministrationService leaseAdministrationService,
    IDhcpReservationRepository reservationRepository,
    IUnitOfWork unitOfWork
) : ControllerBase
{
    /// <summary>
    ///     This action lists DHCP leases, one page at a time, for every scope or only the one named
    ///     by <paramref name="scopeId" />. Returns 404 for an unknown scope. Requires
    ///     <c>dhcpleases:read</c>.
    /// </summary>
    [HttpGet]
    [ReadFromReplica]
    [RequirePermission("dhcpleases:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DhcpLeaseDetailPagedResultExample))]
    public async Task<ActionResult<PagedResult<DhcpLeaseDetail>>> List(
        [FromQuery] Guid? scopeId,
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    )
    {
        (int skip, int take) = (pagination ?? new PaginationQuery()).Normalize();

        if (scopeId is null)
        {
            IReadOnlyList<LeaseEntity> allLeases = await leaseRepository.SearchAsync(
                skip,
                take,
                stoppingToken
            );
            int allTotalCount = await leaseRepository.CountAsync(stoppingToken);

            return Ok(
                new PagedResult<DhcpLeaseDetail>(
                    [.. allLeases.Select(ToDetail)],
                    skip,
                    take,
                    allTotalCount
                )
            );
        }

        DhcpScopeEntity scope = await scopeRepository.GetByIdAsync(scopeId.Value, stoppingToken);
        if (scope is null)
            throw new NotFoundException("DhcpScope", scopeId.Value.ToString());

        IReadOnlyList<LeaseEntity> scopedLeases = await leaseRepository.SearchByScopeIdAsync(
            scope.Id,
            skip,
            take,
            stoppingToken
        );
        int scopedTotalCount = await leaseRepository.CountByScopeIdAsync(scope.Id, stoppingToken);

        return Ok(
            new PagedResult<DhcpLeaseDetail>(
                [.. scopedLeases.Select(ToDetail)],
                skip,
                take,
                scopedTotalCount
            )
        );
    }

    /// <summary>
    ///     This action returns one lease. Returns 404 for an unknown id. Requires
    ///     <c>dhcpleases:read</c>.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ReadFromReplica]
    [RequirePermission("dhcpleases:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DhcpLeaseDetailExample))]
    public async Task<ActionResult<DhcpLeaseDetail>> Get(Guid id, CancellationToken stoppingToken)
    {
        LeaseEntity lease = await leaseRepository.GetByIdAsync(id, stoppingToken);
        if (lease is null)
            throw new NotFoundException("DhcpLease", id.ToString());

        return Ok(ToDetail(lease));
    }

    /// <summary>
    ///     This action force-releases a lease so an operator can reclaim a stuck or stale address
    ///     without waiting for the client's RELEASE or the expiry sweep. It makes the same
    ///     change and raises the same lease-changed event as a client release, so the
    ///     address can be handed out again at once and any DNS record the lease registered is
    ///     removed. Releasing a lease that is already released succeeds and changes nothing.
    ///     Returns 404 for an unknown id. Requires <c>dhcpleases:manage</c>.
    /// </summary>
    [HttpPost("{id:guid}/release")]
    [RequirePermission("dhcpleases:manage")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(DhcpLeaseDetailExample))]
    public async Task<ActionResult<DhcpLeaseDetail>> Release(
        Guid id,
        CancellationToken stoppingToken
    )
    {
        LeaseEntity lease = await leaseAdministrationService.ForceReleaseAsync(id, stoppingToken);
        if (lease is null)
            throw new NotFoundException("DhcpLease", id.ToString());

        return Ok(ToDetail(lease));
    }

    /// <summary>
    ///     Creates an enabled reservation for the client and address of a current lease.
    ///     Returns 400 for invalid leases including delegated prefixes, 404 for a missing
    ///     lease or scope and 409 for a reserved client or address. Requires
    ///     <c>dhcpscopes:write</c>.
    /// </summary>
    [HttpPost("{id:guid}/reservation")]
    [RequirePermission("dhcpscopes:write")]
    [ProducesResponseType<DhcpReservationDetail>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [SwaggerResponseExample(StatusCodes.Status201Created, typeof(DhcpReservationDetailExample))]
    public async Task<ActionResult<DhcpReservationDetail>> Reserve(
        Guid id,
        CancellationToken stoppingToken
    )
    {
        LeaseEntity lease = await leaseRepository.GetByIdAsync(id, stoppingToken);
        if (lease is null)
            throw new NotFoundException("DhcpLease", id.ToString());

        if (lease.PrefixLength is not null)
            throw new ValidationException(
                "A delegated prefix cannot be converted into an address reservation."
            );

        if (
            lease.State != LeaseStateEnum.Active
            || lease.LeaseExpiresAtUtc <= DateTimeOffset.UtcNow
        )
            throw new ValidationException(
                "Only an active lease can be converted into a reservation."
            );

        DhcpScopeEntity scope = await scopeRepository.GetByIdAsync(lease.ScopeId, stoppingToken);
        if (scope is null)
            throw new NotFoundException("DhcpScope", lease.ScopeId.ToString());

        if (scope.ProtocolVersion != lease.ProtocolVersion)
            throw new ValidationException("The lease and its scope must use the same IP version.");

        DhcpReservationEntity reservation = await DhcpReservationWriter.CreateAsync(
            scope,
            new DhcpReservationWriteRequest(
                lease.ClientIdentifier,
                lease.IpAddress,
                lease.HostName
            ),
            reservationRepository,
            unitOfWork,
            stoppingToken
        );

        return CreatedAtAction(
            nameof(DhcpReservationsController.Get),
            "DhcpReservations",
            new { scopeId = scope.Id, id = reservation.Id },
            DhcpReservationWriter.ToDetail(reservation)
        );
    }

    /// <summary>
    ///     This method converts a lease entity to its API representation.
    /// </summary>
    private static DhcpLeaseDetail ToDetail(LeaseEntity lease) =>
        new(
            lease.Id,
            lease.ProtocolVersion,
            lease.ScopeName,
            lease.ClientIdentifier,
            lease.IpAddress,
            lease.HostName,
            lease.State,
            lease.LeaseObtainedAtUtc,
            lease.LeaseExpiresAtUtc,
            lease.CreatedAtUtc,
            lease.UpdatedAtUtc,
            lease.PrefixLength
        );
}
