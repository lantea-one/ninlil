using System.Net;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.ClientIdentity;

/// <summary>
///     Selects a client group from the transport peer's address for authoritative answers.
///     Labels and client-supplied subnet hints cannot select a private view.
/// </summary>
public interface IClientNetworkGroupResolver
{
    /// <summary>Returns the most specific enabled network's group, or null for an unmatched peer.</summary>
    ValueTask<Guid?> ResolveAsync(IPAddress peer, CancellationToken stoppingToken = default);
}
