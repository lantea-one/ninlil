using System.Net;
using System.Net.Sockets;

// Define our namespace.
namespace Ninlil.Dns.Protocol.Plain.Tests.Fakes;

/// <summary>
///     This class picks candidate ports and usable loopback addresses for the listen-address tests,
///     which use real sockets. Ports are drawn at random from the dynamic range, never a fixed
///     number, because CI runners run DNS and DHCP services of their own.
/// </summary>
public static class LocalAddresses
{
    /// <summary>
    ///     This property contains an address from the TEST-NET-1 documentation range (RFC 5737),
    ///     which is not assigned to any host, so binding it fails with "cannot assign requested
    ///     address".
    /// </summary>
    public static IPAddress Unassigned { get; } = IPAddress.Parse("192.0.2.1");

    /// <summary>
    ///     This constant is how many times <see cref="StartOnFreePortAsync{T}" /> starts a host
    ///     before it gives up.
    /// </summary>
    private const int MaximumHostStarts = 10;

    /// <summary>Maximum attempts to pair an OS-assigned UDP port with the test's TCP occupant.</summary>
    public const int PortSearchLimit = 2000;

    /// <summary>
    ///     Starts both transports on one candidate port. Port zero assigns a different number to
    ///     each socket. Random dynamic ports spread retries across Windows' separate TCP and UDP
    ///     exclusions, where sequential ports can be unavailable for hundreds of attempts.
    /// </summary>
    /// <param name="tryStart">
    ///     Starts the host on the given port. It returns <see langword="null" /> after cleaning up
    ///     when the listeners could not bind that port.
    /// </param>
    public static async Task<T> StartOnFreePortAsync<T>(Func<int, Task<T>> tryStart)
        where T : class
    {
        for (int attempt = 1; attempt <= MaximumHostStarts; attempt++)
        {
            T host = await tryStart(Random.Shared.Next(DynamicPortStart, DynamicPortEnd + 1));

            if (host is not null)
                return host;
        }

        throw new InvalidOperationException("No free port could be bound by the listeners.");
    }

    /// <summary>
    ///     This method returns a second loopback address distinct from 127.0.0.1 that this host can
    ///     bind: <c>::1</c> when IPv6 is available, otherwise <c>127.0.0.2</c> (Linux routes all of
    ///     127.0.0.0/8 to loopback), or <see langword="null" /> when neither works.
    /// </summary>
    public static IPAddress OtherLoopback() =>
        CanBind(IPAddress.IPv6Loopback) ? IPAddress.IPv6Loopback
        : CanBind(IPAddress.Parse("127.0.0.2")) ? IPAddress.Parse("127.0.0.2")
        : null;

    /// <summary>This method reports whether a UDP socket can be bound to an address.</summary>
    public static bool CanBind(IPAddress address)
    {
        try
        {
            using Socket socket = new(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(address, 0));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    // IANA dynamic port range (RFC 6335 §6).
    private const int DynamicPortStart = 49152;
    private const int DynamicPortEnd = 65535;
}
