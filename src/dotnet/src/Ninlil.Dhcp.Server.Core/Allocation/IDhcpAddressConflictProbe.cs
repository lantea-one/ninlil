using System.Net;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Allocation;

/// <summary>Checks a fresh DHCPv4 candidate for an existing listener before the server offers it.</summary>
public interface IDhcpAddressConflictProbe
{
    /// <summary>Returns true if the candidate answers the echo request within the timeout.</summary>
    Task<bool> IsInUseAsync(
        IPAddress address,
        TimeSpan timeout,
        CancellationToken stoppingToken = default
    );
}
