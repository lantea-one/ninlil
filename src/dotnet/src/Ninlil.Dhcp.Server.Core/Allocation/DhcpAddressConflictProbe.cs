using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Allocation;

/// <summary>
///     Uses ICMP echo to detect addresses already in use before DHCPv4 allocation (RFC 2131 §2.2).
///     An unavailable local ping facility must not take the DHCP server offline.
/// </summary>
internal sealed class DhcpAddressConflictProbe(ILogger<DhcpAddressConflictProbe> logger)
    : IDhcpAddressConflictProbe
{
    private int warned;

    /// <inheritdoc />
    public async Task<bool> IsInUseAsync(
        IPAddress address,
        TimeSpan timeout,
        CancellationToken stoppingToken = default
    )
    {
        stoppingToken.ThrowIfCancellationRequested();
        try
        {
            using Ping ping = new();
            PingReply reply = await ping.SendPingAsync(
                address,
                timeout,
                cancellationToken: stoppingToken
            );
            return reply.Status == IPStatus.Success;
        }
        catch (Exception exception)
            when (exception
                    is PingException
                        or SocketException
                        or PlatformNotSupportedException
                        or UnauthorizedAccessException
            )
        {
            stoppingToken.ThrowIfCancellationRequested();
            if (Interlocked.Exchange(ref warned, 1) == 0)
                logger.LogWarning(
                    exception,
                    "DHCPv4 could not check an address with ICMP. Offers continue without confirmation when the probe fails. Check the server's ping permissions."
                );
            return false;
        }
    }
}
