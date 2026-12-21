using Microsoft.Extensions.Logging;
using Ninlil.Dhcp.Common.Identity;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Allocation;

/// <summary>Restricted scopes accept enabled reservations, manual and DHCP registrations, and acknowledged discoveries.</summary>
internal sealed class DhcpKnownClientPolicy(
    IDhcpReservationRepository reservations,
    IDnsClientRepository clients,
    IDnsClientAddressRepository addresses,
    DhcpUnknownClientLogLimiter limiter,
    ILogger<DhcpKnownClientPolicy> logger
) : IDhcpKnownClientPolicy
{
    /// <inheritdoc />
    public async Task<bool> IsKnownAsync(
        DhcpScopeEntity scope,
        string clientIdentifier,
        CancellationToken stoppingToken
    )
    {
        if (!scope.KnownClientsOnly)
            return true;
        DhcpReservationEntity reservation = await reservations.FindByClientIdentifierAsync(
            scope.Id,
            clientIdentifier,
            stoppingToken
        );
        if (reservation is { IsDisabled: false })
            return true;

        DnsClientAddressEntity row = await addresses.GetByIdentifierAsync(
            clientIdentifier,
            scope.ProtocolVersion,
            stoppingToken
        );
        if (row is null)
        {
            IReadOnlySet<string> keys =
                scope.ProtocolVersion == InternetProtocolVersionEnum.IPv6
                    ? DhcpClientIdentifierLinkKeys.FromDhcpv6Identifier(clientIdentifier)
                    : DhcpClientIdentifierLinkKeys.FromDhcpv4Identifier(clientIdentifier);
            foreach (string key in keys)
            {
                if (key.StartsWith("mac:", StringComparison.Ordinal))
                {
                    string mac = Dhcpv4ClientIdentifier.Format(Convert.FromHexString(key[4..]));
                    row =
                        await addresses.GetByIdentifierAsync(
                            mac,
                            InternetProtocolVersionEnum.IPv4,
                            stoppingToken
                        )
                        ?? await addresses.GetByIdentifierAsync(
                            "01:" + mac,
                            InternetProtocolVersionEnum.IPv4,
                            stoppingToken
                        );
                }
                else if (key.StartsWith("duid:", StringComparison.Ordinal))
                {
                    string duid = Dhcpv4ClientIdentifier.Format(Convert.FromHexString(key[5..]));
                    if (scope.ProtocolVersion == InternetProtocolVersionEnum.IPv4)
                        row = await addresses.GetByIdentifierAsync(
                            duid,
                            InternetProtocolVersionEnum.IPv6,
                            stoppingToken
                        );
                    row ??= await FindEmbeddedDuidAsync(duid, key, stoppingToken);
                }
                if (row is not null)
                    break;
            }
        }
        if (row is not null)
        {
            DnsClientEntity device = await clients.GetByIdAsync(row.ClientId, stoppingToken);
            if (
                device is not null
                && (device.Origin != DnsClientOriginEnum.Discovered || device.IsAcknowledged)
            )
                return true;
        }
        if (logger.IsEnabled(LogLevel.Debug) && limiter.ShouldLog(clientIdentifier))
            logger.LogDebug(
                "Declined unknown DHCP client {ClientIdentifier} in scope {ScopeName}.",
                clientIdentifier,
                scope.Name
            );
        return false;
    }

    // RFC 4361 §6.1 prefixes the DUID with type 255 and an IAID that the DHCPv6
    // request need not share. Narrow the query in storage, then verify the link
    // key and reject ambiguous devices just as registry auto-population does.
    private async Task<DnsClientAddressEntity> FindEmbeddedDuidAsync(
        string duid,
        string key,
        CancellationToken stoppingToken
    )
    {
        string suffix = ":" + duid;
        var candidates = await addresses.ListAsync(
            address =>
                address.ProtocolVersion == InternetProtocolVersionEnum.IPv4
                && address.ClientIdentifier.StartsWith("ff:")
                && address.ClientIdentifier.EndsWith(suffix),
            stoppingToken
        );
        DnsClientAddressEntity match = null;
        foreach (DnsClientAddressEntity candidate in candidates)
        {
            if (
                !DhcpClientIdentifierLinkKeys
                    .FromDhcpv4Identifier(candidate.ClientIdentifier)
                    .Contains(key)
            )
                continue;
            if (match is not null && match.ClientId != candidate.ClientId)
                return null;
            match = candidate;
        }
        return match;
    }
}
