using System.Net;
using System.Net.Sockets;

// Define our namespace.
namespace Ninlil.Benchmarks.Tests.Fakes;

/// <summary>
///     Checks whether the test runner can open a UDP socket on a given loopback address.
/// </summary>
internal static class LocalAddresses
{
    /// <summary>Returns whether a UDP socket can bind to the address on a temporary port.</summary>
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
}
