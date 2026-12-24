using System.Net;
using Ninlil.Dns.Server.Core.ClientIdentity;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering;

/// <summary>
///     Shares the network snapshot and group change notifications with filtering. Authoritative
///     views use the peer address even when domain filtering is switched off.
/// </summary>
internal sealed class ClientNetworkGroupResolver(DnsFilterConfigurationCache cache)
    : IClientNetworkGroupResolver
{
    /// <inheritdoc/>
    public async ValueTask<Guid?> ResolveAsync(
        IPAddress peer,
        CancellationToken stoppingToken = default
    ) => (await cache.GetNetworkConfigurationAsync(stoppingToken)).MatchNetwork(peer);
}
