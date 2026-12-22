using System.Net;
using System.Net.Sockets;
using Ninlil.Common.Extension.Sockets;

// Define our namespace.
namespace Ninlil.Common.Extension.Tests.Sockets;

/// <summary>
///     These tests cover <see cref="UdpConnectionResetSocketExtension" /> over real UDP sockets on
///     the IPv4 loopback with OS-assigned ports. On Windows they send to a port nobody listens on
///     (which makes the stack report an ICMP port-unreachable) and check that the next receive
///     still returns a datagram from another sender; a control socket without the call shows the
///     failure the extension prevents. On other systems the call must be a harmless no-op.
/// </summary>
public class UdpConnectionResetSocketExtensionTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     The Windows listener accepts a later datagram after an unreachable response to its
    ///     send.
    /// </summary>
    [Fact]
    public async Task IgnoreIcmpPortUnreachable_AfterASendToAClosedPort_StillReceivesFromAnotherSender()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using Socket listener = CreateBoundSocket();
        listener.IgnoreIcmpPortUnreachable();

        await ProvokeIcmpPortUnreachableAsync(listener);

        using Socket sender = CreateBoundSocket();
        sender.SendTo([1, 2, 3], listener.LocalEndPoint);

        Assert.Equal(3, await ReceiveLengthAsync(listener));
    }

    /// <summary>
    ///     The control confirms that Windows delivers a connection reset without the socket
    ///     option.
    /// </summary>
    [Fact]
    public async Task WithoutTheCall_AfterASendToAClosedPort_TheNextReceiveFailsWithConnectionReset()
    {
        // The control establishes that the same send triggers a connection reset on Windows.
        if (!OperatingSystem.IsWindows())
            return;

        using Socket listener = CreateBoundSocket();

        await ProvokeIcmpPortUnreachableAsync(listener);

        using Socket sender = CreateBoundSocket();
        sender.SendTo([1, 2, 3], listener.LocalEndPoint);

        SocketException failure = await Assert.ThrowsAsync<SocketException>(() =>
            ReceiveLengthAsync(listener)
        );
        Assert.Equal(SocketError.ConnectionReset, failure.SocketErrorCode);
    }

    /// <summary>
    ///     Applying the option preserves ordinary UDP receipt on each supported platform.
    /// </summary>
    [Fact]
    public async Task IgnoreIcmpPortUnreachable_OnAnySystem_LeavesTheSocketReceiving()
    {
        // The option is a no-op where the stack already accepts a subsequent datagram.
        using Socket listener = CreateBoundSocket();
        listener.IgnoreIcmpPortUnreachable();

        using Socket sender = CreateBoundSocket();
        sender.SendTo([9, 9], listener.LocalEndPoint);

        Assert.Equal(2, await ReceiveLengthAsync(listener));
    }

    private static Socket CreateBoundSocket()
    {
        Socket socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return socket;
    }

    /// <summary>
    ///     This helper closes an OS-assigned loopback socket to obtain a destination for an
    ///     unreachable-port response, then waits for the stack to deliver it to the sender.
    /// </summary>
    private static async Task ProvokeIcmpPortUnreachableAsync(Socket listener)
    {
        IPEndPoint closed;

        using (Socket gone = CreateBoundSocket())
            closed = (IPEndPoint)gone.LocalEndPoint;

        listener.SendTo([0], closed);
        await Task.Delay(300);
    }

    private static async Task<int> ReceiveLengthAsync(Socket socket)
    {
        using CancellationTokenSource timeout = new(Timeout);
        SocketReceiveFromResult result = await socket.ReceiveFromAsync(
            new byte[64],
            new IPEndPoint(IPAddress.Any, 0),
            timeout.Token
        );
        return result.ReceivedBytes;
    }
}
