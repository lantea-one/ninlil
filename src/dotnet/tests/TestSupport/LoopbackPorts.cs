using System.Net;
using System.Net.Sockets;

// Define our namespace.
namespace Ninlil.TestSupport;

/// <summary>
///     Provides loopback endpoints for DNS fixtures that need one port for both transports
///     or a TCP destination that refuses connections.
/// </summary>
internal static class LoopbackPorts
{
    // Windows can exclude hundreds of consecutive UDP ports while still assigning them to TCP.
    private const int PortSearchLimit = 2000;

    /// <summary>
    ///     Keeps the TCP listener open while binding UDP to the same OS-assigned port.
    ///     The caller owns both sockets.
    /// </summary>
    public static (TcpListener Tcp, UdpClient Udp, int Port) BindPair()
    {
        for (int attempt = 1; ; attempt++)
        {
            TcpListener tcp = new(IPAddress.Loopback, 0);
            UdpClient udp = null;
            try
            {
                tcp.Start();
                int port = ((IPEndPoint)tcp.LocalEndpoint).Port;
                udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
                return (tcp, udp, port);
            }
            catch (Exception error)
            {
                tcp.Stop();
                udp?.Dispose();

                // Only a conflict on the UDP side calls for a different TCP port.
                if (udp == null || attempt >= PortSearchLimit || !IsPortConflict(error))
                    throw;
            }
        }
    }

    private static bool IsPortConflict(Exception error) =>
        error is SocketException socket
        && (
            socket.SocketErrorCode == SocketError.AddressAlreadyInUse
            || (OperatingSystem.IsWindows() && socket.SocketErrorCode == SocketError.AccessDenied)
        );

    /// <summary>
    ///     Binds a TCP socket without listening. The caller keeps it open during the refused
    ///     connection attempt so another listener cannot claim its port.
    /// </summary>
    public static Socket BindWithoutListening()
    {
        Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
