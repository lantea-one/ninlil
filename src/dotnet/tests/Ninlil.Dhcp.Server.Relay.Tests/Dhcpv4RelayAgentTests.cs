using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dhcp.Common.Enum;
using Ninlil.Dhcp.Common.Statistics;
using Ninlil.Dhcp.Common.Wire;
using Ninlil.Dhcp.Protocol.Dhcpv4;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Relay.Tests;

/// <summary>
///     This class tests the forwarding side of <see cref="Dhcpv4RelayAgent" />: <c>giaddr</c> and
///     hops handling for first and chained hops, Relay Agent Information, the hop limit and an
///     empty upstream list, plus the client-side reply socket that leaves from the <c>giaddr</c>
///     link. Each test calls <see cref="Dhcpv4RelayAgent.HandleRequestAsync" />
///     directly and reads what arrives on a loopback UDP socket acting as the upstream server.
///     The full path through <see cref="Dhcpv4UdpListener" /> is covered by
///     <see cref="Dhcpv4RelayRoundTripTests" />.
/// </summary>
public sealed class Dhcpv4RelayAgentTests
{
    /// <summary>
    ///     A second relay increments the hop count but leaves the first relay's address in <c>giaddr</c>
    ///     so replies can find the client link.
    /// </summary>
    [Fact]
    public async Task ChainedRequest_WithAnAlreadySetGiaddr_PreservesItButStillIncrementsHops()
    {
        IPAddress thisRelayAddress = IPAddress.Parse("127.0.0.11");
        IPAddress upstreamRelayAddress = IPAddress.Parse("127.0.0.12");

        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            thisRelayAddress,
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort
        );

        Dhcpv4Message request = new()
        {
            OperationCode = Dhcpv4OperationCodeEnum.BootRequest,
            TransactionId = 0x1111_2222,
            HardwareAddressLength = 6,
            ClientHardwareAddress = [0x02, 0x00, 0x00, 0x00, 0x00, 0x03],
            // Already forwarded by another relay: giaddr set, hops at 1.
            RelayAgentIpAddress = upstreamRelayAddress,
            Hops = 1,
        };
        request.SetMessageType(Dhcpv4MessageTypeEnum.Discover);

        await agent.HandleRequestAsync(
            request,
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        UdpReceiveResult received = await upstreamSocket.ReceiveAsync(timeout.Token);

        Assert.True(
            Dhcpv4MessageReader.TryRead(
                received.Buffer,
                out Dhcpv4Message forwarded,
                out string reason
            ),
            reason
        );

        // RFC 1542 Section 4.1.1: a relay never modifies a non-zero giaddr, so it is unchanged.
        Assert.Equal(upstreamRelayAddress, forwarded.RelayAgentIpAddress);
        // Every relay increments hops, first or not (RFC 1542 Section 4.1.1).
        Assert.Equal((byte)2, forwarded.Hops);
    }

    /// <summary>
    ///     On the first hop the upstream server sees this relay's address and both configured option 82
    ///     identifiers.
    /// </summary>
    [Fact]
    public async Task FirstHopRequest_SetsGiaddrToThisRelaysOwnAddress_AndAddsOption82WhenConfigured()
    {
        IPAddress thisRelayAddress = IPAddress.Parse("127.0.0.13");

        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            thisRelayAddress,
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort,
            circuitId: "circuit-42",
            remoteId: "remote-99"
        );

        Dhcpv4Message request = new()
        {
            OperationCode = Dhcpv4OperationCodeEnum.BootRequest,
            TransactionId = 0x3333_4444,
            HardwareAddressLength = 6,
            ClientHardwareAddress = [0x02, 0x00, 0x00, 0x00, 0x00, 0x04],
        };
        request.SetMessageType(Dhcpv4MessageTypeEnum.Discover);

        await agent.HandleRequestAsync(
            request,
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        UdpReceiveResult received = await upstreamSocket.ReceiveAsync(timeout.Token);

        Assert.True(
            Dhcpv4MessageReader.TryRead(
                received.Buffer,
                out Dhcpv4Message forwarded,
                out string reason
            ),
            reason
        );
        Assert.Equal(thisRelayAddress, forwarded.RelayAgentIpAddress);
        Assert.Equal((byte)1, forwarded.Hops);
        Assert.True(forwarded.TryGetRelayAgentCircuitId(out byte[] circuitId));
        Assert.Equal("circuit-42", System.Text.Encoding.ASCII.GetString(circuitId));
        Assert.True(forwarded.TryGetRelayAgentRemoteId(out byte[] remoteId));
        Assert.Equal("remote-99", System.Text.Encoding.ASCII.GetString(remoteId));
    }

    /// <summary>
    ///     A packet arriving at 16 hops still qualifies for forwarding. The upstream socket receives it
    ///     with the count incremented to 17.
    /// </summary>
    [Fact]
    public async Task RequestAtTheHopLimit_IsForwardedWithHopsIncremented()
    {
        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            IPAddress.Parse("127.0.0.14"),
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort
        );

        Dhcpv4Message request = CreateRequestWithHops(0x5555_6666, 16);

        await agent.HandleRequestAsync(
            request,
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        UdpReceiveResult received = await upstreamSocket.ReceiveAsync(timeout.Token);

        Assert.True(
            Dhcpv4MessageReader.TryRead(
                received.Buffer,
                out Dhcpv4Message forwarded,
                out string reason
            ),
            reason
        );

        // RFC 1542 Section 4.1.1: only "hops" above 16 is discarded, so 16 is relayed, and
        // "The value of the 'hops' field MUST be incremented" puts 17 on the wire.
        Assert.Equal((byte)17, forwarded.Hops);
    }

    /// <summary>
    ///     A request above the hop limit produces one drop in the relay counters and no upstream
    ///     datagram.
    /// </summary>
    [Fact]
    public async Task RequestAboveTheHopLimit_IsDroppedRatherThanForwarded()
    {
        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        DhcpMessageCounters counters = new();
        using Dhcpv4RelayAgent agent = CreateAgent(
            IPAddress.Parse("127.0.0.17"),
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort,
            counters: counters
        );

        Dhcpv4Message request = CreateRequestWithHops(0x5555_6667, 17);

        await agent.HandleRequestAsync(
            request,
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await upstreamSocket.ReceiveAsync(timeout.Token)
        );
        var snapshot = counters.Drain();
        Assert.Equal(1, snapshot.V4Relay[(int)DhcpRelayCountEnum.Dropped]);
        Assert.Equal(1, snapshot.V4Relay.Sum());
    }

    /// <summary>
    ///     This method builds a client DISCOVER with the given "hops" value.
    /// </summary>
    private static Dhcpv4Message CreateRequestWithHops(uint transactionId, byte hops)
    {
        Dhcpv4Message request = new()
        {
            OperationCode = Dhcpv4OperationCodeEnum.BootRequest,
            TransactionId = transactionId,
            HardwareAddressLength = 6,
            ClientHardwareAddress = [0x02, 0x00, 0x00, 0x00, 0x00, 0x05],
            Hops = hops,
        };
        request.SetMessageType(Dhcpv4MessageTypeEnum.Discover);
        return request;
    }

    /// <summary>
    ///     A relay without a destination can accept a DISCOVER without raising an exception.
    /// </summary>
    [Fact]
    public async Task RequestWithNoUpstreamServersConfigured_IsDroppedRatherThanThrowing()
    {
        using Dhcpv4RelayAgent agent = CreateAgent(
            IPAddress.Parse("127.0.0.15"),
            upstreamServerAddresses: [],
            upstreamServerPort: 67
        );

        Dhcpv4Message request = new()
        {
            OperationCode = Dhcpv4OperationCodeEnum.BootRequest,
            TransactionId = 0x7777_8888,
            HardwareAddressLength = 6,
            ClientHardwareAddress = [0x02, 0x00, 0x00, 0x00, 0x00, 0x06],
        };
        request.SetMessageType(Dhcpv4MessageTypeEnum.Discover);

        // Passes if nothing throws; the request is dropped with a warning.
        await agent.HandleRequestAsync(
            request,
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );
    }

    /// <summary>
    ///     A reply from outside the configured server list must never reach the client socket.
    /// </summary>
    [Fact]
    public async Task Reply_FromAnAddressThatIsNotAnUpstreamServer_IsNotRelayedToTheClient()
    {
        IPAddress relayAddress = IPAddress.Parse("127.0.0.16");

        using UdpClient clientSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int clientPort = ((IPEndPoint)clientSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            relayAddress,
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamServerPort: 67,
            clientPort: clientPort
        );

        // The right giaddr, but sent by a host that is not a configured upstream server.
        await agent.HandleRequestAsync(
            CreateOffer(relayAddress),
            new IPEndPoint(IPAddress.Parse("192.0.2.99"), 67),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await clientSocket.ReceiveAsync(timeout.Token)
        );
    }

    /// <summary>
    ///     The client receives the offered address from a reply sent by a configured server.
    /// </summary>
    [Fact]
    public async Task Reply_FromAConfiguredUpstreamServer_IsRelayedToTheClient()
    {
        IPAddress relayAddress = IPAddress.Parse("127.0.0.17");

        using UdpClient clientSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int clientPort = ((IPEndPoint)clientSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            relayAddress,
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamServerPort: 67,
            clientPort: clientPort
        );

        // An IPv4-mapped source (a dual-stack listener socket) matches the IPv4 entry.
        await agent.HandleRequestAsync(
            CreateOffer(relayAddress),
            new IPEndPoint(IPAddress.Loopback.MapToIPv6(), 67),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        UdpReceiveResult received = await clientSocket.ReceiveAsync(timeout.Token);

        Assert.True(
            Dhcpv4MessageReader.TryRead(
                received.Buffer,
                out Dhcpv4Message relayed,
                out string reason
            ),
            reason
        );
        Assert.Equal(IPAddress.Parse("203.0.113.78"), relayed.YourIpAddress);
    }

    /// <summary>
    ///     Invalid identifiers disable option 82 without stopping forwarding. Repeated requests generate
    ///     only one configuration error.
    /// </summary>
    [Fact]
    public async Task InvalidConfiguredIds_ForwardWithoutOption82AndLogOneError()
    {
        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        ErrorCountingLogger logger = new();
        using Dhcpv4RelayAgent agent = CreateAgent(
            IPAddress.Parse("127.0.0.16"),
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort,
            circuitId: new string('a', 254),
            logger: logger
        );

        for (int attempt = 0; attempt < 2; attempt++)
        {
            await agent.HandleRequestAsync(
                CreateDiscover(giaddr: IPAddress.Any, withOption82: false),
                new IPEndPoint(IPAddress.Loopback, 0),
                CancellationToken.None
            );

            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            UdpReceiveResult received = await upstreamSocket.ReceiveAsync(timeout.Token);
            Assert.True(
                Dhcpv4MessageReader.TryRead(received.Buffer, out Dhcpv4Message forwarded, out _)
            );
            Assert.False(forwarded.TryGetRawOption(82, out _));
        }

        Assert.Equal(1, logger.ErrorCount);
    }

    /// <summary>
    ///     A request that claims relay information without a relay address must not reach the upstream
    ///     server.
    /// </summary>
    [Fact]
    public async Task ClientRequestWithOption82AndNoGiaddr_IsNotForwarded()
    {
        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            IPAddress.Parse("127.0.0.17"),
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort
        );

        await agent.HandleRequestAsync(
            CreateDiscover(giaddr: IPAddress.Any, withOption82: true),
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await upstreamSocket.ReceiveAsync(timeout.Token)
        );
    }

    /// <summary>
    ///     The circuit identifier supplied by the first relay survives a second hop.
    /// </summary>
    [Fact]
    public async Task ChainedRequestWithOption82_IsForwardedUnchanged()
    {
        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            IPAddress.Parse("127.0.0.18"),
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort
        );

        await agent.HandleRequestAsync(
            CreateDiscover(giaddr: IPAddress.Parse("127.0.0.19"), withOption82: true),
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        UdpReceiveResult received = await upstreamSocket.ReceiveAsync(timeout.Token);
        Assert.True(
            Dhcpv4MessageReader.TryRead(received.Buffer, out Dhcpv4Message forwarded, out _)
        );
        Assert.True(forwarded.TryGetRelayAgentCircuitId(out byte[] circuitId));
        Assert.Equal("upstream-relay", System.Text.Encoding.ASCII.GetString(circuitId));
    }

    /// <summary>
    ///     RFC 3046 §2.1.1 requires a second relay to preserve the original circuit ID and
    ///     relay address without adding its own remote ID.
    /// </summary>
    [Fact]
    public async Task ChainedRequestWithOption82_WhenTheRelayAddsIds_KeepsTheOptionAndGiaddrUnchanged()
    {
        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            IPAddress.Parse("127.0.0.20"),
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort,
            circuitId: "this-relay",
            remoteId: "this-remote"
        );

        await agent.HandleRequestAsync(
            CreateDiscover(giaddr: IPAddress.Parse("127.0.0.21"), withOption82: true),
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        UdpReceiveResult received = await upstreamSocket.ReceiveAsync(timeout.Token);
        Assert.True(
            Dhcpv4MessageReader.TryRead(received.Buffer, out Dhcpv4Message forwarded, out _)
        );
        Assert.Equal(IPAddress.Parse("127.0.0.21"), forwarded.RelayAgentIpAddress);
        Assert.True(forwarded.TryGetRelayAgentCircuitId(out byte[] circuitId));
        Assert.Equal("upstream-relay", System.Text.Encoding.ASCII.GetString(circuitId));
        Assert.False(forwarded.TryGetRelayAgentRemoteId(out _));
    }

    /// <summary>
    ///     A relay must not claim a circuit on behalf of an earlier hop that omitted option 82.
    /// </summary>
    [Fact]
    public async Task ChainedRequestWithoutOption82_WhenTheRelayAddsIds_IsForwardedWithoutOne()
    {
        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            IPAddress.Parse("127.0.0.22"),
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort,
            circuitId: "this-relay",
            remoteId: "this-remote"
        );

        await agent.HandleRequestAsync(
            CreateDiscover(giaddr: IPAddress.Parse("127.0.0.23"), withOption82: false),
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        UdpReceiveResult received = await upstreamSocket.ReceiveAsync(timeout.Token);
        Assert.True(
            Dhcpv4MessageReader.TryRead(received.Buffer, out Dhcpv4Message forwarded, out _)
        );
        Assert.Equal(IPAddress.Parse("127.0.0.23"), forwarded.RelayAgentIpAddress);
        Assert.False(forwarded.TryGetRelayAgentCircuitId(out _));
        Assert.False(forwarded.TryGetRelayAgentRemoteId(out _));
    }

    /// <summary>
    ///     A relay configured to add option 82 rejects requests that claim its own address
    ///     in <c>giaddr</c> (RFC 3046 §2.1.1).
    /// </summary>
    [Fact]
    public async Task RequestWhoseGiaddrIsTheRelaysOwnAddress_WhenTheRelayAddsIds_IsNotForwarded()
    {
        IPAddress relayAddress = IPAddress.Parse("127.0.0.24");
        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            relayAddress,
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort,
            circuitId: "this-relay"
        );

        await agent.HandleRequestAsync(
            CreateDiscover(giaddr: relayAddress, withOption82: false),
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await upstreamSocket.ReceiveAsync(timeout.Token)
        );
    }

    /// <summary>
    ///     The address check in RFC 3046 §2.1.1 applies to relays that add option 82. With
    ///     insertion disabled, the relay forwards the request with <c>giaddr</c> intact.
    /// </summary>
    [Fact]
    public async Task RequestWhoseGiaddrIsTheRelaysOwnAddress_WhenTheRelayAddsNoIds_IsForwarded()
    {
        IPAddress relayAddress = IPAddress.Parse("127.0.0.25");
        using UdpClient upstreamSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int upstreamPort = ((IPEndPoint)upstreamSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            relayAddress,
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamPort
        );

        await agent.HandleRequestAsync(
            CreateDiscover(giaddr: relayAddress, withOption82: false),
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        UdpReceiveResult received = await upstreamSocket.ReceiveAsync(timeout.Token);
        Assert.True(
            Dhcpv4MessageReader.TryRead(received.Buffer, out Dhcpv4Message forwarded, out _)
        );
        Assert.Equal(relayAddress, forwarded.RelayAgentIpAddress);
    }

    /// <summary>
    ///     The client observes the local relay address in <c>giaddr</c> as the source of the reply.
    /// </summary>
    [Fact]
    public async Task Reply_ForAGiaddrOnALocalLink_LeavesFromTheGiaddr()
    {
        // 127.0.0.2 is local on Linux (all of 127.0.0.0/8 is). Where it cannot be bound the test
        // returns early, so it reports as passed, not skipped.
        if (!CanBind(IPAddress.Parse("127.0.0.2")))
            return;

        IPAddress relayAddress = IPAddress.Parse("127.0.0.2");

        using UdpClient clientSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int clientPort = ((IPEndPoint)clientSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            relayAddress,
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamServerPort: 67,
            clientPort: clientPort
        );

        await agent.HandleRequestAsync(
            CreateOffer(relayAddress),
            new IPEndPoint(IPAddress.Loopback, 67),
            CancellationToken.None
        );

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        UdpReceiveResult received = await clientSocket.ReceiveAsync(timeout.Token);

        // The source address is the relay's address on the client link, not the address the
        // routing table would pick.
        Assert.Equal(relayAddress, received.RemoteEndPoint.Address);
    }

    /// <summary>
    ///     If the relay address has no local interface, replies still reach the client and the fallback
    ///     produces one warning.
    /// </summary>
    [Fact]
    public async Task Reply_ForAGiaddrNoInterfaceOwns_IsStillDeliveredAndOneWarningIsLogged()
    {
        IPAddress relayAddress = IPAddress.Parse("192.0.2.123");
        WarningCountingLogger<Dhcpv4RelayAgent> logger = new();

        using UdpClient clientSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int clientPort = ((IPEndPoint)clientSocket.Client.LocalEndPoint).Port;
        using Dhcpv4RelayAgent agent = CreateAgent(
            relayAddress,
            upstreamServerAddresses: ["127.0.0.1"],
            upstreamServerPort: 67,
            clientPort: clientPort,
            logger: logger
        );

        for (int attempt = 0; attempt < 2; attempt++)
        {
            await agent.HandleRequestAsync(
                CreateOffer(relayAddress),
                new IPEndPoint(IPAddress.Loopback, 67),
                CancellationToken.None
            );

            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            UdpReceiveResult received = await clientSocket.ReceiveAsync(timeout.Token);
            Assert.True(Dhcpv4MessageReader.TryRead(received.Buffer, out _, out _));
        }

        // One summary for the missing interface, however many replies follow.
        Assert.Single(logger.Warnings);
    }

    /// <summary>
    ///     This method says whether the machine lets a UDP socket bind the address. Tests that
    ///     need an address such as <c>127.0.0.2</c> return early when it does not.
    /// </summary>
    private static bool CanBind(IPAddress address)
    {
        try
        {
            using UdpClient probe = new(new IPEndPoint(address, 0));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    ///     This method builds a DISCOVER, optionally carrying a Circuit ID in option 82.
    /// </summary>
    private static Dhcpv4Message CreateDiscover(IPAddress giaddr, bool withOption82)
    {
        Dhcpv4Message request = new()
        {
            OperationCode = Dhcpv4OperationCodeEnum.BootRequest,
            TransactionId = 0x7777_0001,
            HardwareAddressLength = 6,
            ClientHardwareAddress = [0x02, 0x00, 0x00, 0x00, 0x00, 0x08],
            RelayAgentIpAddress = giaddr,
        };
        request.SetMessageType(Dhcpv4MessageTypeEnum.Discover);

        if (withOption82)
            request.SetRelayAgentInformation(
                circuitId: System.Text.Encoding.ASCII.GetBytes("upstream-relay")
            );

        return request;
    }

    /// <summary>
    ///     This class is a logger that counts the entries logged at Error level.
    /// </summary>
    private sealed class ErrorCountingLogger : ILogger<Dhcpv4RelayAgent>
    {
        private int errorCount;

        /// <summary>This property contains the number of Error entries logged so far.</summary>
        public int ErrorCount => Volatile.Read(ref errorCount);

        /// <inheritdoc />
        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        )
        {
            if (logLevel == LogLevel.Error)
                Interlocked.Increment(ref errorCount);
        }
    }

    /// <summary>
    ///     This method builds an OFFER carrying the given <c>giaddr</c> that the relay delivers by
    ///     unicast to the loopback address (through <c>ciaddr</c>).
    /// </summary>
    private static Dhcpv4Message CreateOffer(IPAddress giaddr)
    {
        Dhcpv4Message offer = new()
        {
            OperationCode = Dhcpv4OperationCodeEnum.BootReply,
            TransactionId = 0x9999_0001,
            HardwareAddressLength = 6,
            ClientHardwareAddress = [0x02, 0x00, 0x00, 0x00, 0x00, 0x07],
            YourIpAddress = IPAddress.Parse("203.0.113.78"),
            RelayAgentIpAddress = giaddr,
            ClientIpAddress = IPAddress.Loopback,
        };
        offer.SetMessageType(Dhcpv4MessageTypeEnum.Offer);
        return offer;
    }

    /// <summary>
    ///     This method builds a <see cref="Dhcpv4RelayAgent" /> by hand, without dependency
    ///     injection, with a fixed relay address and the given upstream servers.
    /// </summary>
    private static Dhcpv4RelayAgent CreateAgent(
        IPAddress relayAddress,
        IReadOnlyList<string> upstreamServerAddresses,
        int upstreamServerPort,
        string circuitId = null,
        string remoteId = null,
        int clientPort = 68,
        ILogger<Dhcpv4RelayAgent> logger = null,
        IDhcpMessageCounters counters = null
    ) =>
        new(
            Options.Create(
                new Dhcpv4RelayOptions
                {
                    Enable = true,
                    UpstreamServerAddresses = [.. upstreamServerAddresses],
                    UpstreamServerPort = upstreamServerPort,
                    RelayAgentCircuitId = circuitId,
                    RelayAgentRemoteId = remoteId,
                }
            ),
            Options.Create(new Dhcpv4ProtocolOptions { ClientPort = clientPort }),
            new FixedDhcpv4RelayAgentAddressProvider(relayAddress),
            logger ?? NullLogger<Dhcpv4RelayAgent>.Instance,
            counters
        );
}
