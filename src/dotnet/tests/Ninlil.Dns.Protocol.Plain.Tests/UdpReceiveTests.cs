using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Protocol.Plain.Tests.Fakes;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Protocol.Plain.Tests;

/// <summary>
///     This class tests how <see cref="UdpDnsListener" /> hands datagrams to the pipeline, over a
///     real loopback socket with a fake resolver behind a real
///     <see cref="DnsQueryProcessingPipeline" />. The pipeline keeps a reference to each query's
///     bytes for the life of the query, so every datagram must reach it in an array of its own;
///     one test holds a first query inside the resolver while a second arrives and checks the
///     first one's bytes did not change. The other tests check that many clients get exactly
///     one correct answer each, that stopping the listener ends its receive loops without a
///     warning in the log, and (Windows only) that a client closing its port before the reply
///     neither logs a warning nor blocks the next query. The listener binds port 0 and the tests
///     read the port from <see cref="UdpDnsListener.BoundPort" />.
/// </summary>
public sealed class UdpReceiveTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>
    ///     Checks that each in-flight datagram retains a distinct byte array matching the original
    ///     query and receives its own transaction ID.
    /// </summary>
    [Fact]
    public async Task TwoDatagramsBackToBack_KeepTheirOwnBytesWhileTheFirstIsStillProcessed()
    {
        await using Host host = await Host.StartAsync(holdFirstQuery: true);

        using UdpClient first = new(AddressFamily.InterNetwork);
        first.Connect(IPAddress.Loopback, host.Port);
        using UdpClient second = new(AddressFamily.InterNetwork);
        second.Connect(IPAddress.Loopback, host.Port);

        // Different lengths and contents, so a shared receive buffer would show in the first
        // query's bytes as soon as the second datagram overwrites it.
        byte[] firstDatagram = DnsMessageWriter.Write(BuildQuery(1, "first-datagram.example."));
        byte[] secondDatagram = DnsMessageWriter.Write(BuildQuery(2, "b.example."));
        Assert.NotEqual(firstDatagram.Length, secondDatagram.Length);

        await first.SendAsync(firstDatagram);
        await host.Resolver.FirstQueryHeld.Task.WaitAsync(Timeout);

        await second.SendAsync(secondDatagram);
        await host.Resolver.SecondQuerySeen.Task.WaitAsync(Timeout);

        // The first query is still inside the resolver; its bytes are what it arrived with.
        byte[] firstSeen = host.Resolver.RawMessages[0];
        byte[] secondSeen = host.Resolver.RawMessages[1];
        Assert.NotSame(firstSeen, secondSeen);
        Assert.Equal(firstDatagram, firstSeen);
        Assert.Equal(secondDatagram, secondSeen);

        host.Resolver.ReleaseFirstQuery();

        Assert.Equal(1, await ReceiveIdAsync(first));
        Assert.Equal(2, await ReceiveIdAsync(second));
    }

    /// <summary>
    ///     Checks that concurrent clients receive the expected IDs without duplicate or missing
    ///     resolver calls.
    /// </summary>
    [Fact]
    public async Task TwoHundredQueriesFromTwentyClients_AreEachAnsweredOnceWithTheirOwnId()
    {
        await using Host host = await Host.StartAsync(holdFirstQuery: false);

        const int clients = 20;
        const int queriesEach = 10;

        Task<List<ushort>>[] runs = Enumerable
            .Range(0, clients)
            .Select(client => RunClientAsync(host.Port, client, queriesEach))
            .ToArray();
        List<ushort>[] received = await Task.WhenAll(runs);

        for (int client = 0; client < clients; client++)
        {
            // Each client sent IDs client * 100 + 0..9 one at a time and must get exactly those
            // back, in order, with no reply that belongs to another client.
            Assert.Equal(
                Enumerable.Range(0, queriesEach).Select(i => (ushort)(client * 100 + i)),
                received[client]
            );
        }

        Assert.Equal(clients * queriesEach, host.Resolver.QueryCount);
    }

    /// <summary>
    ///     Checks that listener shutdown stops receive work and leaves subsequent probes unanswered.
    /// </summary>
    [Fact]
    public async Task StopAsync_EndsTheReceiveLoopsAndLeavesNothingListening()
    {
        Host host = await Host.StartAsync(holdFirstQuery: false);
        int port = host.Port;

        await host.DisposeAsync();

        // A datagram sent after the stop gets no answer: the socket is closed, so the send may
        // fail or be dropped, and no reply arrives either way.
        using UdpClient client = new(AddressFamily.InterNetwork);
        client.Connect(IPAddress.Loopback, port);

        try
        {
            await client.SendAsync(DnsMessageWriter.Write(BuildQuery(7, "late.example.")));
            using CancellationTokenSource window = new(TimeSpan.FromMilliseconds(300));
            await Assert.ThrowsAnyAsync<Exception>(async () =>
                await client.ReceiveAsync(window.Token)
            );
        }
        catch (SocketException)
        {
            // ICMP port unreachable surfaced on the connected socket: also "nothing listening".
        }
    }

    /// <summary>
    ///     Checks that stopping after a successful exchange does not warn about cancellations in
    ///     pending receives.
    /// </summary>
    [Fact]
    public async Task StopAsync_WhileReceiveLoopsArePending_LogsNoWarning()
    {
        CapturingLogger<UdpDnsListener> logger = new();
        Host host = await Host.StartAsync(holdFirstQuery: false, logger);

        // One answered query first: the receive that follows it is the one a stop aborts. Closing
        // the socket makes Windows fail that pending receive with SocketError.OperationAborted
        // (995), which is the stop itself and not worth a warning in the service's log.
        using UdpClient client = new(AddressFamily.InterNetwork);
        client.Connect(IPAddress.Loopback, host.Port);
        await client.SendAsync(DnsMessageWriter.Write(BuildQuery(5, "before-stop.example.")));
        Assert.Equal(5, await ReceiveIdAsync(client));

        await host.DisposeAsync();

        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    /// <summary>
    ///     Checks that an unreachable reply destination leaves the receive loop able to serve the
    ///     next client without warning.
    /// </summary>
    [Fact]
    public async Task AClientThatClosesItsPortBeforeTheReply_DoesNotLogAWarningOrBlockTheNextQuery()
    {
        // On Windows the reply to a closed port makes the stack report an ICMP port-unreachable,
        // which fails the listener's next receive with ConnectionReset (10054) unless the
        // socket turned that off (SIO_UDP_CONNRESET). Windows only.
        if (!OperatingSystem.IsWindows())
            return;

        CapturingLogger<UdpDnsListener> logger = new();
        await using Host host = await Host.StartAsync(holdFirstQuery: true, logger);

        // The first query is held in the resolver, so the client can close its port before the
        // reply goes out.
        using (UdpClient vanishing = new(AddressFamily.InterNetwork))
        {
            vanishing.Connect(IPAddress.Loopback, host.Port);
            await vanishing.SendAsync(DnsMessageWriter.Write(BuildQuery(1, "vanishing.example.")));
            await host.Resolver.FirstQueryHeld.Task.WaitAsync(Timeout);
        }

        host.Resolver.ReleaseFirstQuery();

        // Give the reply, the ICMP message and the receive that would fail time to happen.
        await Task.Delay(500);

        using UdpClient next = new(AddressFamily.InterNetwork);
        next.Connect(IPAddress.Loopback, host.Port);
        await next.SendAsync(DnsMessageWriter.Write(BuildQuery(2, "next.example.")));

        Assert.Equal(2, await ReceiveIdAsync(next));
        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    private static async Task<List<ushort>> RunClientAsync(int port, int client, int count)
    {
        using UdpClient udp = new(AddressFamily.InterNetwork);
        udp.Connect(IPAddress.Loopback, port);
        List<ushort> ids = [];

        for (int index = 0; index < count; index++)
        {
            ushort id = (ushort)(client * 100 + index);
            await udp.SendAsync(DnsMessageWriter.Write(BuildQuery(id, "many.example.")));
            ids.Add(await ReceiveIdAsync(udp));
        }

        return ids;
    }

    private static async Task<ushort> ReceiveIdAsync(UdpClient client)
    {
        using CancellationTokenSource timeout = new(Timeout);
        UdpReceiveResult reply = await client.ReceiveAsync(timeout.Token);
        return BinaryPrimitives.ReadUInt16BigEndian(reply.Buffer);
    }

    private static DnsMessage BuildQuery(ushort id, string name) =>
        new()
        {
            Id = id,
            Opcode = DnsOpcodeEnum.Query,
            RecursionDesired = true,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse(name),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
        };

    /// <summary>
    ///     This class owns one test's pipeline and UDP listener on the IPv4 loopback address,
    ///     started on a free port and stopped on dispose.
    /// </summary>
    private sealed class Host : IAsyncDisposable
    {
        private DnsQueryProcessingPipeline _pipeline;
        private UdpDnsListener _udp;

        /// <summary>
        ///     Provides the UDP port returned by the listener after binding port zero.
        /// </summary>
        public int Port { get; private set; }

        /// <summary>
        ///     Provides the resolver that captures each datagram and can pause the first response.
        /// </summary>
        public CapturingResolver Resolver { get; private init; }

        /// <summary>
        ///     Starts the loopback pipeline and waits for the UDP bind before returning the host.
        /// </summary>
        public static async Task<Host> StartAsync(
            bool holdFirstQuery,
            ILogger<UdpDnsListener> listenerLogger = null
        )
        {
            Host host = new() { Resolver = new CapturingResolver(holdFirstQuery) };

            host._pipeline = new DnsQueryProcessingPipeline(
                new DnsQueryDispatcher([host.Resolver], new NoOpEventPublisher()),
                new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                    new DnsQueryProcessingPipelineOptions()
                ),
                NullLogger<DnsQueryProcessingPipeline>.Instance
            );
            await host._pipeline.StartAsync(CancellationToken.None);

            host._udp = new UdpDnsListener(
                host._pipeline,
                new StaticOptionsMonitor<PlainProtocolOptions>(
                    new PlainProtocolOptions { Port = 0, ListenAddresses = "127.0.0.1" }
                ),
                listenerLogger ?? NullLogger<UdpDnsListener>.Instance
            );
            await host._udp.StartAsync(CancellationToken.None);

            // The listener binds in ExecuteAsync, which may run after StartAsync returns, so wait
            // until it reports listening or a failed bind.
            for (
                int attempt = 0;
                attempt < 3000
                    && !host._udp.IsListening
                    && host._udp.FailedListenAddresses.Count == 0;
                attempt++
            )
                await Task.Delay(10);

            Assert.True(host._udp.IsListening);

            // The listener asked the OS for a port; read the one it got.
            host.Port = host._udp.BoundPort;
            return host;
        }

        /// <summary>
        ///     Stops pending receives before shutting down and disposing the pipeline.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            // StopAsync returns only when ExecuteAsync, and so every receive loop, has ended.
            await _udp.StopAsync(CancellationToken.None);
            await _pipeline.StopAsync(CancellationToken.None);
            await _pipeline.DisposeAsync();
        }
    }

    /// <summary>
    ///     This resolver records the array each query's raw message is (the array the listener
    ///     handed over) and a copy of its bytes at the time the resolver saw it. When asked to,
    ///     it holds the first query until the test releases it, so a second datagram can arrive
    ///     while the first is still being processed. It answers with an empty NOERROR response.
    /// </summary>
    private sealed class CapturingResolver(bool holdFirstQuery) : IDnsQueryResolver
    {
        private readonly TaskCompletionSource _releaseFirst = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly ConcurrentQueue<byte[]> _rawMessages = new();
        private int _queryCount;

        /// <summary>
        ///     This property completes when the first query has reached the resolver and is held.
        /// </summary>
        public TaskCompletionSource FirstQueryHeld { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        ///     This property completes when the second query has reached the resolver.
        /// </summary>
        public TaskCompletionSource SecondQuerySeen { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        ///     This property lists the raw message of each query, in arrival order.
        /// </summary>
        public List<byte[]> RawMessages => [.. _rawMessages];

        /// <summary>
        ///     This property contains the number of queries the resolver has seen.
        /// </summary>
        public int QueryCount => Volatile.Read(ref _queryCount);

        /// <summary>
        ///     This method lets the held first query finish.
        /// </summary>
        public void ReleaseFirstQuery() => _releaseFirst.TrySetResult();

        /// <inheritdoc />
        public async ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            _rawMessages.Enqueue(context.RawMessage);
            int number = Interlocked.Increment(ref _queryCount);

            if (number == 2)
                SecondQuerySeen.TrySetResult();

            if (holdFirstQuery && number == 1)
            {
                FirstQueryHeld.TrySetResult();
                await _releaseFirst.Task.WaitAsync(stoppingToken);
            }

            return DnsQueryResolution.Handled(
                new DnsMessage
                {
                    Id = context.Request.Id,
                    IsResponse = true,
                    Opcode = context.Request.Opcode,
                    ResponseCode = DnsResponseCodeEnum.NoError,
                    Questions = { context.Request.Questions[0] },
                }
            );
        }
    }

    /// <summary>This publisher discards every event.</summary>
    private sealed class NoOpEventPublisher : IDnsServerEventPublisher
    {
        /// <summary>
        ///     Ignores server events that the UDP socket tests do not inspect.
        /// </summary>
        public void Publish(IDnsServerEvent domainEvent) { }
    }
}
