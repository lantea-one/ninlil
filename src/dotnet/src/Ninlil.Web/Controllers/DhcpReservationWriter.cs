using System.Net;
using System.Net.Sockets;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Net;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Applies the same reservation validation and creation rules to direct writes and
///     lease conversions.
/// </summary>
internal static class DhcpReservationWriter
{
    /// <summary>
    ///     Validates and saves a reservation for an existing scope. Database constraints
    ///     enforce uniqueness if another request reserves the same client or address.
    /// </summary>
    internal static async Task<DhcpReservationEntity> CreateAsync(
        DhcpScopeEntity scope,
        DhcpReservationWriteRequest request,
        IDhcpReservationRepository reservationRepository,
        IUnitOfWork unitOfWork,
        CancellationToken stoppingToken
    )
    {
        Guid scopeId = scope.Id;
        if (scope.Kind == DhcpScopeKindEnum.PrefixDelegation)
            throw new ValidationException(
                "A reservation cannot be created against a 'PrefixDelegation' scope -- RFC 9915 "
                    + "defines no delegated-prefix reservation shape of its own."
            );

        if (
            !TryValidate(
                request,
                scope,
                out string clientIdentifier,
                out string ipAddress,
                out string error
            )
        )
            throw new ValidationException(error);

        if (
            await reservationRepository.FindByClientIdentifierAsync(
                scopeId,
                clientIdentifier,
                stoppingToken
            )
            is not null
        )
            throw new ConflictException(
                $"Client '{clientIdentifier}' already has a reservation in this scope."
            );

        if (
            await reservationRepository.FindByIpAddressAsync(scopeId, ipAddress, stoppingToken)
            is not null
        )
            throw new ConflictException(
                $"Address '{ipAddress}' is already reserved in this scope."
            );

        DhcpReservationEntity reservation = new()
        {
            Id = Guid.NewGuid(),
            ScopeId = scopeId,
            ClientIdentifier = clientIdentifier,
            IpAddress = ipAddress,
            HostName = request.HostName,
            IsDisabled = request.IsDisabled,
            Comments = request.Comments,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

        await reservationRepository.AddAsync(reservation, stoppingToken);
        await unitOfWork.SaveChangesAsync(stoppingToken);

        return reservation;
    }

    /// <summary>
    ///     This method checks that a reservation request has a client identifier that
    ///     <see cref="ClientIdentifierFormat.TryNormalize" /> accepts and a valid IP address of the
    ///     scope's family (IPv4 for a DHCPv4 scope, IPv6 for a DHCPv6 scope), and
    ///     returns both in the form stored: the identifier in normal form and the address as
    ///     <see cref="IPAddress.ToString()" /> writes it, which is the form the DHCP engine
    ///     compares.
    /// </summary>
    internal static bool TryValidate(
        DhcpReservationWriteRequest request,
        DhcpScopeEntity scope,
        out string clientIdentifier,
        out string ipAddress,
        out string error
    )
    {
        error = null;
        clientIdentifier = null;
        ipAddress = null;

        if (request is null || string.IsNullOrWhiteSpace(request.ClientIdentifier))
        {
            error = "'clientIdentifier' is required.";
            return false;
        }

        if (!ClientIdentifierFormat.TryNormalize(request.ClientIdentifier, out clientIdentifier))
        {
            error = ClientIdentifierFormat.AcceptedFormsMessage;
            return false;
        }

        if (
            string.IsNullOrWhiteSpace(request.IpAddress)
            || !IPAddress.TryParse(request.IpAddress, out IPAddress parsed)
        )
        {
            error = $"'{request.IpAddress}' is not a valid IP address.";
            return false;
        }

        // A reservation of the wrong family cannot be put in a reply, so the device would get no
        // answer; refuse it here instead.
        if (
            scope is not null
            && parsed.AddressFamily
                != (
                    scope.ProtocolVersion == InternetProtocolVersionEnum.IPv6
                        ? AddressFamily.InterNetworkV6
                        : AddressFamily.InterNetwork
                )
        )
        {
            bool scopeIsIPv6 = scope.ProtocolVersion == InternetProtocolVersionEnum.IPv6;
            error =
                $"'{request.IpAddress}' is an {(scopeIsIPv6 ? "IPv4" : "IPv6")} address, but scope "
                + $"'{scope.Name}' is a DHCPv{(scopeIsIPv6 ? "6" : "4")} scope and needs an "
                + $"{(scopeIsIPv6 ? "IPv6" : "IPv4")} address.";
            return false;
        }

        ipAddress = parsed.ToString();
        return true;
    }

    /// <summary>
    ///     This method converts a reservation entity to its API representation.
    /// </summary>
    internal static DhcpReservationDetail ToDetail(DhcpReservationEntity reservation) =>
        new(
            reservation.Id,
            reservation.ScopeId,
            reservation.ClientIdentifier,
            reservation.IpAddress,
            reservation.HostName,
            reservation.IsDisabled,
            reservation.Comments,
            reservation.CreatedAtUtc,
            reservation.UpdatedAtUtc
        );
}
