using System.Buffers;
using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Protocol.DnsCrypt;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.DnsCrypt;
using Ninlil.Dns.Server.Forwarding.Clients;
using Ninlil.Dns.Server.Forwarding.Definition;
using Ninlil.Dns.Server.Forwarding.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Tests;

/// <summary>
///     This class tests <see cref="DnsCryptForwarderClient" /> and <see cref="DnsCryptStampParser" />
///     end to end against Ninlil's <see cref="DnsCryptUdpListener" /> on a loopback port, standing
///     in for a third-party DNSCrypt resolver. The round trip uses sockets, X25519 and Ed25519
///     crypto and certificate discovery, with no mocks; a fixed-answer dispatcher sits behind the
///     listener. The truncation and receive-loop tests also run a <see cref="DnsCryptTcpListener" />
///     on its own port. A <see cref="LoopbackRelay" /> exposes both listeners on one port,
///     counts TCP connections and can inject garbage datagrams before the real UDP reply.
/// </summary>
public class DnsCryptForwarderClientTests
{
    /// <summary>
    ///     Supplies a predictable address so the encrypted loopback exchange can be verified after
    ///     decryption.
    /// </summary>
    private sealed class FixedAnswerDispatcher(DnsMessage response) : IDnsQueryDispatcher
    {
        /// <summary>
        ///     Copies the incoming transaction and question into the fixture's fixed positive
        ///     response.
        /// </summary>
        public ValueTask<DnsMessage> DispatchAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            DnsMessage answered = new()
            {
                Id = context.Request.Id,
                IsResponse = response.IsResponse,
                Opcode = response.Opcode,
                ResponseCode = response.ResponseCode,
            };
            // A real resolver repeats the question; the client rejects a reply without it.
            answered.Questions.AddRange(context.Request.Questions);
            answered.Answers.AddRange(response.Answers);
            return ValueTask.FromResult(answered);
        }
    }

    private static string BuildStamp(string address, byte[] providerPublicKey, string providerName)
    {
        ArrayBufferWriter<byte> buffer = new();
        buffer.GetSpan(1)[0] = 0x01;
        buffer.Advance(1);

        Span<byte> props = buffer.GetSpan(8);
        props.Clear();
        buffer.Advance(8);

        WriteLengthPrefixed(buffer, System.Text.Encoding.ASCII.GetBytes(address));
        WriteLengthPrefixed(buffer, providerPublicKey);
        WriteLengthPrefixed(buffer, System.Text.Encoding.UTF8.GetBytes(providerName));

        return "sdns://" + Base64Url.EncodeToString(buffer.WrittenSpan);
    }

    private static void WriteLengthPrefixed(IBufferWriter<byte> buffer, byte[] value)
    {
        buffer.GetSpan(1)[0] = (byte)value.Length;
        buffer.Advance(1);
        value.CopyTo(buffer.GetSpan(value.Length));
        buffer.Advance(value.Length);
    }

    /// <summary>
    ///     Checks that a configured stamp reaches the loopback DNSCrypt listener and returns the
    ///     expected decoded DNS answer.
    /// </summary>
    [Fact]
    public async Task ForwardAsync_CompletesARealEncryptedRoundTripAgainstARealDnsCryptListener()
    {
        string statePath = Path.Combine(
            Path.GetTempPath(),
            $"forwarding-dnscrypt-test-{Guid.NewGuid():N}.json"
        );

        try
        {
            DnsCryptOptions options = new()
            {
                Enable = true,
                // Port 0: the operating system picks a free port and the listener reports it.
                Port = 0,
                ProviderName = "test.example",
                CertificateStateFilePath = statePath,
                EnabledEsVersions = [DnsCryptEsVersion.XChaCha20Poly1305],
                CertificateRotationInterval = TimeSpan.FromMinutes(10),
                CertificateValidityDuration = TimeSpan.FromMinutes(20),
                CertificateClockSkewTolerance = TimeSpan.Zero,
            };
            IOptions<DnsCryptOptions> optionsWrapped = Options.Create(options);
            IOptionsMonitor<DnsCryptOptions> optionsMonitor =
                new StaticOptionsMonitor<DnsCryptOptions>(options);

            FileDnsCryptCertificateStore store = new(
                optionsWrapped,
                NullLogger<FileDnsCryptCertificateStore>.Instance
            );
            DnsCryptCertificateRotationService rotationService = new(
                store,
                optionsMonitor,
                NullLogger<DnsCryptCertificateRotationService>.Instance
            );
            await rotationService.StartAsync(CancellationToken.None);

            for (int attempt = 0; attempt < 40 && store.Entries.Count < 1; attempt++)
                await Task.Delay(50);

            Assert.NotEmpty(store.Entries);

            DnsMessage cannedResponse = new()
            {
                IsResponse = true,
                Opcode = DnsOpcodeEnum.Query,
                ResponseCode = DnsResponseCodeEnum.NoError,
            };
            cannedResponse.Answers.Add(
                new DnsResourceRecord(
                    DnsName.Parse("forwarded.example."),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet,
                    300,
                    [10, 20, 30, 40]
                )
            );

            DnsQueryProcessingPipeline pipeline = new(
                new FixedAnswerDispatcher(cannedResponse),
                new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                    new DnsQueryProcessingPipelineOptions()
                ),
                NullLogger<DnsQueryProcessingPipeline>.Instance
            );
            await pipeline.StartAsync(CancellationToken.None);

            DnsCryptUdpListener listener = new(
                pipeline,
                store,
                optionsMonitor,
                NullLogger<DnsCryptUdpListener>.Instance
            );
            await listener.StartAsync(CancellationToken.None);

            // The hosted service binds on its own task, so wait for it to report.
            for (int attempt = 0; attempt < 80 && !listener.IsListening; attempt++)
                await Task.Delay(25);

            Assert.True(listener.IsListening);
            int port = listener.BoundPort;

            string stamp = BuildStamp(
                $"127.0.0.1:{port}",
                store.ProviderKeyPair.PublicKeyWireFormat,
                "2.dnscrypt-cert.test.example"
            );

            UpstreamForwarderDefinition definition = DnsCryptStampParser.Parse(stamp);

            Assert.Equal(UpstreamForwarderProtocolEnum.DnsCrypt, definition.Protocol);
            Assert.Equal(IPAddress.Loopback, definition.Address);
            Assert.Equal(port, definition.Port);
            Assert.Equal("2.dnscrypt-cert.test.example", definition.DnsCryptProviderName);

            DnsMessage query = new()
            {
                Id = 4242,
                Opcode = DnsOpcodeEnum.Query,
                RecursionDesired = true,
            };
            query.Questions.Add(
                new DnsQuestion(
                    DnsName.Parse("forwarded.example."),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                )
            );

            DnsCryptForwarderClient client = new();
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));

            DnsMessage response = await client.ForwardAsync(definition, query, timeout.Token);

            Assert.Equal(4242, response.Id);
            Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
            Assert.Single(response.Answers);
            Assert.Equal(new IPAddress([10, 20, 30, 40]), new IPAddress(response.Answers[0].Data));

            await listener.StopAsync(CancellationToken.None);
            await pipeline.StopAsync(CancellationToken.None);
            await rotationService.StopAsync(CancellationToken.None);
        }
        finally
        {
            if (File.Exists(statePath))
                File.Delete(statePath);
        }
    }

    /// <summary>
    ///     This dispatcher answers every query with a fixed number of A records for the queried name
    ///     and records the ID of each query it sees, so a test can tell a UDP query from its TCP
    ///     retry.
    /// </summary>
    private sealed class RecordingDispatcher(int answerCount) : IDnsQueryDispatcher
    {
        /// <summary>
        ///     This property lists the message ID of every query that reached the dispatcher, in
        ///     arrival order.
        /// </summary>
        public ConcurrentQueue<ushort> QueryIds { get; } = new();

        /// <inheritdoc />
        public ValueTask<DnsMessage> DispatchAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            QueryIds.Enqueue(context.Request.Id);

            DnsMessage answered = new()
            {
                Id = context.Request.Id,
                IsResponse = true,
                Opcode = DnsOpcodeEnum.Query,
                ResponseCode = DnsResponseCodeEnum.NoError,
            };
            answered.Questions.AddRange(context.Request.Questions);

            for (int index = 0; index < answerCount; index++)
                answered.Answers.Add(
                    new DnsResourceRecord(
                        context.Request.Questions[0].Name,
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet,
                        300,
                        [10, 0, 0, (byte)(index + 1)]
                    )
                );

            return ValueTask.FromResult(answered);
        }
    }

    /// <summary>
    ///     This enum is what a <see cref="LoopbackRelay" /> does to the first datagram a client
    ///     sends, which is the plaintext certificate discovery query.
    /// </summary>
    private enum RelayFaultEnum
    {
        /// <summary>The relay forwards every datagram.</summary>
        None,

        /// <summary>The relay drops the datagram, so the client gets no reply.</summary>
        DropFirstUdpDatagram,

        /// <summary>The relay answers with the query itself, QR and TC set and no answers.</summary>
        TruncateFirstUdpReply,
    }

    /// <summary>
    ///     This class sits between the client and the real DNSCrypt listeners on one loopback port,
    ///     for UDP and TCP. It counts accepted TCP connections (the production TCP listener has no
    ///     counter) and, when asked, sends 50 random bytes to the client before each real UDP reply
    ///     of every client socket after the first (the first is certificate discovery, which takes
    ///     the first datagram by design). It is a relay, so garbage arrives from the same source
    ///     address the client expects. It also records the length of every datagram and of every
    ///     TCP frame the client sends, so a test can check the padding the client chose, and it can
    ///     fail the first datagram of the first client socket (<see cref="RelayFaultEnum" />), which
    ///     is certificate discovery.
    /// </summary>
    private sealed class LoopbackRelay : IAsyncDisposable
    {
        /// <summary>
        ///     Bound the search for a port the relay can hold on both transports. Windows can
        ///     assign hundreds of consecutive TCP ports that it excludes from UDP binds.
        /// </summary>
        private const int PortSearchLimit = 2000;

        private readonly Socket udp;
        private readonly TcpListener tcp;
        private readonly IPEndPoint udpUpstream;
        private readonly IPEndPoint tcpUpstream;
        private readonly bool garbageBeforeUdpReplies;
        private readonly CancellationTokenSource stop = new();
        private readonly ConcurrentDictionary<EndPoint, Socket> sessions = new();
        private readonly ConcurrentBag<Task> workers = [];
        private readonly Task udpLoop;
        private readonly Task tcpLoop;
        private readonly RelayFaultEnum fault;
        private readonly ConcurrentQueue<int> udpPacketLengths = new();
        private readonly ConcurrentQueue<int> tcpFrameLengths = new();
        private int acceptedTcpConnections;
        private int sessionCount;
        private int datagramCount;

        /// <summary>
        ///     This constructor binds the relay's UDP and TCP sockets to one free loopback port and
        ///     forwards each transport to its own listener.
        /// </summary>
        /// <param name="udpUpstream">The UDP listener's loopback endpoint.</param>
        /// <param name="tcpUpstream">The TCP listener's loopback endpoint.</param>
        /// <param name="garbageBeforeUdpReplies">
        ///     Whether to send garbage ahead of each real UDP reply to the forwarded query.
        /// </param>
        /// <param name="fault">What to do to the first datagram the client sends.</param>
        public LoopbackRelay(
            IPEndPoint udpUpstream,
            IPEndPoint tcpUpstream,
            bool garbageBeforeUdpReplies,
            RelayFaultEnum fault = RelayFaultEnum.None
        )
        {
            this.udpUpstream = udpUpstream;
            this.tcpUpstream = tcpUpstream;
            this.garbageBeforeUdpReplies = garbageBeforeUdpReplies;
            this.fault = fault;

            // A stamp has one port. Windows can exclude a whole range of UDP-assigned ports
            // for TCP, so let TCP choose first and keep it open while binding the UDP side.
            for (int attempt = 1; ; attempt++)
            {
                TcpListener listener = new(IPAddress.Loopback, 0);
                Socket candidate = new(
                    AddressFamily.InterNetwork,
                    SocketType.Dgram,
                    ProtocolType.Udp
                );
                try
                {
                    listener.Start();
                    candidate.Bind(listener.LocalEndpoint);
                    udp = candidate;
                    tcp = listener;
                    break;
                }
                catch (SocketException exception)
                    when (attempt < PortSearchLimit
                        && exception.SocketErrorCode
                            is SocketError.AddressAlreadyInUse
                                or SocketError.AccessDenied
                    )
                {
                    candidate.Dispose();
                    listener.Stop();
                }
                catch
                {
                    candidate.Dispose();
                    listener.Stop();
                    throw;
                }
            }

            udpLoop = Task.Run(() => UdpLoopAsync(stop.Token));
            tcpLoop = Task.Run(() => TcpLoopAsync(stop.Token));
        }

        /// <summary>
        ///     This property contains the port the client talks to.
        /// </summary>
        public int Port => ((IPEndPoint)udp.LocalEndPoint).Port;

        /// <summary>
        ///     This property contains how many TCP connections the relay has accepted.
        /// </summary>
        public int AcceptedTcpConnections => Volatile.Read(ref acceptedTcpConnections);

        /// <summary>
        ///     This property contains the length of every datagram the client sent, in order.
        /// </summary>
        public int[] UdpPacketLengths => udpPacketLengths.ToArray();

        /// <summary>
        ///     This property contains the length of every frame (without its 2-byte prefix) the
        ///     client sent over TCP, in order.
        /// </summary>
        public int[] TcpFrameLengths => tcpFrameLengths.ToArray();

        /// <summary>
        ///     This method forwards each client datagram to the real listener, one upstream socket per
        ///     client socket.
        /// </summary>
        private async Task UdpLoopAsync(CancellationToken stoppingToken)
        {
            byte[] buffer = new byte[65527];

            try
            {
                while (true)
                {
                    SocketReceiveFromResult received = await udp.ReceiveFromAsync(
                        buffer,
                        new IPEndPoint(IPAddress.Any, 0),
                        stoppingToken
                    );
                    EndPoint client = received.RemoteEndPoint;
                    udpPacketLengths.Enqueue(received.ReceivedBytes);

                    if (
                        fault != RelayFaultEnum.None
                        && Interlocked.Increment(ref datagramCount) == 1
                    )
                    {
                        // The first datagram is certificate discovery. A dropped one never gets a
                        // reply; a truncated one gets its own query back with QR and TC set and
                        // no answers.
                        if (fault == RelayFaultEnum.TruncateFirstUdpReply)
                        {
                            byte[] truncated = buffer.AsSpan(0, received.ReceivedBytes).ToArray();
                            truncated[2] |= 0x82;
                            await udp.SendToAsync(truncated, client, stoppingToken);
                        }

                        continue;
                    }

                    if (!sessions.TryGetValue(client, out Socket toUpstream))
                    {
                        // One upstream socket per client socket, so the listener sees one source and
                        // the replies find their way back.
                        bool injectGarbage =
                            garbageBeforeUdpReplies && Interlocked.Increment(ref sessionCount) > 1;
                        toUpstream = new Socket(
                            AddressFamily.InterNetwork,
                            SocketType.Dgram,
                            ProtocolType.Udp
                        );
                        // Bind before the reply task starts: ReceiveFromAsync on an unbound socket
                        // throws, and the SendToAsync below that would bind it runs after the task.
                        toUpstream.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                        sessions[client] = toUpstream;
                        Socket session = toUpstream;
                        workers.Add(
                            Task.Run(() =>
                                UdpRepliesAsync(session, client, injectGarbage, stoppingToken)
                            )
                        );
                    }

                    await toUpstream.SendToAsync(
                        buffer.AsMemory(0, received.ReceivedBytes),
                        udpUpstream,
                        stoppingToken
                    );
                }
            }
            catch (Exception exception) when (EndedByStop(exception, stoppingToken)) { }
        }

        /// <summary>
        ///     This method returns the listener's replies to one client socket, behind garbage when asked.
        /// </summary>
        private async Task UdpRepliesAsync(
            Socket fromUpstream,
            EndPoint client,
            bool injectGarbage,
            CancellationToken stoppingToken
        )
        {
            byte[] buffer = new byte[65527];

            try
            {
                while (true)
                {
                    SocketReceiveFromResult received = await fromUpstream.ReceiveFromAsync(
                        buffer,
                        new IPEndPoint(IPAddress.Any, 0),
                        stoppingToken
                    );

                    if (injectGarbage)
                        await udp.SendToAsync(
                            RandomNumberGenerator.GetBytes(50),
                            client,
                            stoppingToken
                        );

                    await udp.SendToAsync(
                        buffer.AsMemory(0, received.ReceivedBytes),
                        client,
                        stoppingToken
                    );
                }
            }
            catch (Exception exception) when (EndedByStop(exception, stoppingToken)) { }
        }

        /// <summary>
        ///     This method accepts client connections and counts them.
        /// </summary>
        private async Task TcpLoopAsync(CancellationToken stoppingToken)
        {
            try
            {
                while (true)
                {
                    TcpClient client = await tcp.AcceptTcpClientAsync(stoppingToken);
                    Interlocked.Increment(ref acceptedTcpConnections);
                    workers.Add(Task.Run(() => PipeAsync(client, stoppingToken)));
                }
            }
            catch (Exception exception) when (EndedByStop(exception, stoppingToken)) { }
        }

        /// <summary>
        ///     This method copies bytes both ways between a client and the real TCP listener.
        /// </summary>
        private async Task PipeAsync(TcpClient client, CancellationToken stoppingToken)
        {
            try
            {
                using TcpClient toUpstream = new();
                await toUpstream.ConnectAsync(tcpUpstream, stoppingToken);
                Task one = ForwardFramesAsync(
                    client.GetStream(),
                    toUpstream.GetStream(),
                    stoppingToken
                );
                Task two = toUpstream.GetStream().CopyToAsync(client.GetStream(), stoppingToken);
                await Task.WhenAny(one, two);
            }
            catch (Exception exception)
                when (exception is OperationCanceledException or IOException or SocketException) { }
            finally
            {
                client.Dispose();
            }
        }

        /// <summary>
        ///     This method copies the client's length-prefixed frames to the real listener and
        ///     records each frame's length.
        /// </summary>
        private async Task ForwardFramesAsync(
            Stream from,
            Stream to,
            CancellationToken stoppingToken
        )
        {
            byte[] prefix = new byte[2];

            while (true)
            {
                await from.ReadExactlyAsync(prefix, stoppingToken);
                int length = (prefix[0] << 8) | prefix[1];
                byte[] frame = new byte[length];
                await from.ReadExactlyAsync(frame, stoppingToken);
                tcpFrameLengths.Enqueue(length);
                await to.WriteAsync(prefix, stoppingToken);
                await to.WriteAsync(frame, stoppingToken);
            }
        }

        /// <summary>
        ///     This method says whether an exception from a relay loop is the relay stopping and not
        ///     a failure. <see cref="DisposeAsync" /> cancels <c>stop</c> first and closes the
        ///     sockets after, so a receive or accept that fails with an abort after the token is
        ///     cancelled is the stop. Closing a socket, or cancelling a pending operation while the
        ///     socket closes, completes it on Windows with a <see cref="SocketException" /> whose
        ///     code is <see cref="SocketError.OperationAborted" /> (995), not with an
        ///     <see cref="OperationCanceledException" /> or <see cref="ObjectDisposedException" />.
        ///     The same abort before the stop is a real failure and must fail the test.
        /// </summary>
        private static bool EndedByStop(Exception exception, CancellationToken stoppingToken) =>
            exception is OperationCanceledException or ObjectDisposedException
            || (
                exception
                    is SocketException
                    {
                        SocketErrorCode: SocketError.OperationAborted or SocketError.Interrupted
                    }
                && stoppingToken.IsCancellationRequested
            );

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();

            // A queued TCP loop may first call Accept after cancellation. Keep the listener
            // open until both loops observe cancellation and can no longer start workers.
            try
            {
                await Task.WhenAll(udpLoop, tcpLoop).WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                tcp.Stop();
                udp.Dispose();
                foreach (Socket socket in sessions.Values)
                    socket.Dispose();

                await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(5));
                stop.Dispose();
            }
        }
    }

    /// <summary>
    ///     This class runs the real certificate store, rotation service, pipeline, and one
    ///     <see cref="DnsCryptUdpListener" /> and <see cref="DnsCryptTcpListener" /> on independent
    ///     loopback ports behind a <see cref="LoopbackRelay" />, and builds the stamp definition a
    ///     client uses to reach the relay.
    /// </summary>
    private sealed class DnsCryptHarness : IAsyncDisposable
    {
        private readonly string statePath = Path.Combine(
            Path.GetTempPath(),
            $"forwarding-dnscrypt-test-{Guid.NewGuid():N}.json"
        );
        private DnsCryptCertificateRotationService rotationService;
        private DnsQueryProcessingPipeline pipeline;
        private DnsCryptUdpListener udpListener;
        private DnsCryptTcpListener tcpListener;

        /// <summary>
        ///     This property contains the relay the client connects to.
        /// </summary>
        public LoopbackRelay Relay { get; private set; }

        /// <summary>
        ///     This property contains the dispatcher behind the listeners.
        /// </summary>
        public RecordingDispatcher Dispatcher { get; private set; }

        /// <summary>
        ///     This property contains the upstream definition that points at the relay.
        /// </summary>
        public UpstreamForwarderDefinition Definition { get; private set; }

        /// <summary>
        ///     This method starts everything.
        /// </summary>
        /// <param name="answerCount">How many A records every answer carries.</param>
        /// <param name="garbageBeforeUdpReplies">Passed to the relay.</param>
        /// <param name="fault">Passed to the relay.</param>
        public static async Task<DnsCryptHarness> StartAsync(
            int answerCount,
            bool garbageBeforeUdpReplies,
            RelayFaultEnum fault = RelayFaultEnum.None
        )
        {
            DnsCryptHarness harness = new();
            try
            {
                await harness.InitializeAsync(answerCount, garbageBeforeUdpReplies, fault);
                return harness;
            }
            catch
            {
                await harness.DisposeAsync();
                throw;
            }
        }

        /// <summary>
        ///     This method binds the listeners on one shared port, then starts the relay and builds the
        ///     definition.
        /// </summary>
        private async Task InitializeAsync(
            int answerCount,
            bool garbageBeforeUdpReplies,
            RelayFaultEnum fault
        )
        {
            Dispatcher = new RecordingDispatcher(answerCount);
            // Only the relay appears in the DNSCrypt stamp. Each upstream listener can
            // keep the port its own transport assigns without competing for the other one.
            DnsCryptOptions options = new()
            {
                Enable = true,
                ListenAddresses = IPAddress.Loopback.ToString(),
                Port = 0,
                ProviderName = "test.example",
                CertificateStateFilePath = statePath,
                EnabledEsVersions = [DnsCryptEsVersion.XChaCha20Poly1305],
                CertificateRotationInterval = TimeSpan.FromMinutes(10),
                CertificateValidityDuration = TimeSpan.FromMinutes(20),
                CertificateClockSkewTolerance = TimeSpan.Zero,
            };
            IOptionsMonitor<DnsCryptOptions> optionsMonitor =
                new StaticOptionsMonitor<DnsCryptOptions>(options);
            FileDnsCryptCertificateStore store = new(
                Options.Create(options),
                NullLogger<FileDnsCryptCertificateStore>.Instance
            );
            rotationService = new DnsCryptCertificateRotationService(
                store,
                optionsMonitor,
                NullLogger<DnsCryptCertificateRotationService>.Instance
            );
            await rotationService.StartAsync(CancellationToken.None);
            using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(30));
            while (store.Entries.Count == 0 && !rotationService.ExecuteTask.IsCompleted)
                await Task.Delay(10, deadline.Token);
            Assert.NotEmpty(store.Entries);

            pipeline = new DnsQueryProcessingPipeline(
                Dispatcher,
                new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                    new DnsQueryProcessingPipelineOptions()
                ),
                NullLogger<DnsQueryProcessingPipeline>.Instance
            );
            await pipeline.StartAsync(CancellationToken.None);
            udpListener = new DnsCryptUdpListener(
                pipeline,
                store,
                optionsMonitor,
                NullLogger<DnsCryptUdpListener>.Instance
            );
            tcpListener = new DnsCryptTcpListener(
                pipeline,
                store,
                optionsMonitor,
                NullLogger<DnsCryptTcpListener>.Instance
            );
            await udpListener.StartAsync(CancellationToken.None);
            await tcpListener.StartAsync(CancellationToken.None);
            while (
                (!udpListener.IsListening && !udpListener.ExecuteTask.IsCompleted)
                || (!tcpListener.IsListening && !tcpListener.ExecuteTask.IsCompleted)
            )
                await Task.Delay(10, deadline.Token);
            Assert.True(
                udpListener.IsListening,
                string.Join(", ", udpListener.FailedListenAddresses)
            );
            Assert.True(
                tcpListener.IsListening,
                string.Join(", ", tcpListener.FailedListenAddresses)
            );
            Assert.InRange(udpListener.BoundPort, 1, 65535);
            Assert.InRange(tcpListener.BoundPort, 1, 65535);

            Relay = new LoopbackRelay(
                new IPEndPoint(IPAddress.Loopback, udpListener.BoundPort),
                new IPEndPoint(IPAddress.Loopback, tcpListener.BoundPort),
                garbageBeforeUdpReplies,
                fault
            );
            Definition = DnsCryptStampParser.Parse(
                BuildStamp(
                    $"127.0.0.1:{Relay.Port}",
                    store.ProviderKeyPair.PublicKeyWireFormat,
                    "2.dnscrypt-cert.test.example"
                )
            );
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Relay is not null)
                await Relay.DisposeAsync();

            if (udpListener is not null)
                await udpListener.StopAsync(CancellationToken.None);

            if (tcpListener is not null)
                await tcpListener.StopAsync(CancellationToken.None);

            if (pipeline is not null)
                await pipeline.StopAsync(CancellationToken.None);

            if (rotationService is not null)
                await rotationService.StopAsync(CancellationToken.None);

            if (File.Exists(statePath))
                File.Delete(statePath);
        }
    }

    /// <summary>
    ///     This method builds an A query for forwarded.example with the given ID.
    /// </summary>
    private static DnsMessage BuildQuery(ushort id)
    {
        DnsMessage query = new()
        {
            Id = id,
            Opcode = DnsOpcodeEnum.Query,
            RecursionDesired = true,
        };
        query.Questions.Add(
            new DnsQuestion(
                DnsName.Parse("forwarded.example."),
                DnsResourceRecordTypeEnum.A,
                DnsClassEnum.Internet
            )
        );
        return query;
    }

    /// <summary>
    ///     Checks that an oversized UDP answer triggers one TCP connection, sends a fresh upstream
    ///     transaction ID, and restores the caller's ID.
    /// </summary>
    [Fact]
    public async Task ForwardAsync_ForAnAnswerTooBigForUdp_RetriesOverTcpWithANewIdAndKeepsTheCallersId()
    {
        await using DnsCryptHarness harness = await DnsCryptHarness.StartAsync(40, false);
        DnsCryptForwarderClient client = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

        DnsMessage response = await client.ForwardAsync(
            harness.Definition,
            BuildQuery(4242),
            timeout.Token
        );

        Assert.False(response.IsTruncated);
        Assert.Equal(40, response.Answers.Count);
        Assert.Equal(4242, response.Id);
        Assert.Equal(1, harness.Relay.AcceptedTcpConnections);

        ushort[] ids = harness.Dispatcher.QueryIds.ToArray();
        Assert.Equal(2, ids.Length);
        Assert.NotEqual(ids[0], ids[1]);
    }

    /// <summary>
    ///     Checks that unrecognized datagrams received before the response do not disrupt matching
    ///     the valid exchange.
    /// </summary>
    [Fact]
    public async Task ForwardAsync_WithGarbageDatagramsBeforeTheReply_ReturnsTheRealReply()
    {
        await using DnsCryptHarness harness = await DnsCryptHarness.StartAsync(1, true);
        DnsCryptForwarderClient client = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

        DnsMessage response = await client.ForwardAsync(
            harness.Definition,
            BuildQuery(77),
            timeout.Token
        );

        Assert.Single(response.Answers);
        Assert.Equal(77, response.Id);
    }

    /// <summary>
    ///     Checks that a small reply completes after one encrypted UDP query without opening TCP.
    /// </summary>
    [Fact]
    public async Task ForwardAsync_ForASmallAnswer_MakesOneUdpExchangeAndNoTcpConnection()
    {
        await using DnsCryptHarness harness = await DnsCryptHarness.StartAsync(1, false);
        DnsCryptForwarderClient client = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

        DnsMessage response = await client.ForwardAsync(
            harness.Definition,
            BuildQuery(5),
            timeout.Token
        );

        Assert.Single(response.Answers);
        Assert.Equal(0, harness.Relay.AcceptedTcpConnections);
        Assert.Single(harness.Dispatcher.QueryIds);
    }

    /// <summary>
    ///     Checks the minimum encrypted UDP query size and its plaintext block alignment.
    /// </summary>
    [Fact]
    public async Task ForwardAsync_PadsTheUdpQueryToAtLeast256Bytes()
    {
        await using DnsCryptHarness harness = await DnsCryptHarness.StartAsync(1, false);
        DnsCryptForwarderClient client = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

        await client.ForwardAsync(harness.Definition, BuildQuery(5), timeout.Token);

        // DNSCrypt v2 section 3: the padded query must be at least min-query-len, initially 256
        // bytes. The first datagram is certificate discovery; the second is the encrypted query,
        // which adds 68 bytes of envelope (8 magic, 32 key, 12 nonce, 16 MAC) to the padding.
        int[] lengths = harness.Relay.UdpPacketLengths;

        Assert.Equal(2, lengths.Length);
        Assert.True(lengths[1] >= 256 + 68, $"The encrypted query was {lengths[1]} bytes.");
        Assert.Equal(0, (lengths[1] - 68) % 64);
    }

    /// <summary>
    ///     Checks that repeated TCP queries use varying aligned padding lengths within the
    ///     permitted range.
    /// </summary>
    [Fact]
    public async Task ForwardAsync_PadsTheTcpQueryWithARandomOneToTwoHundredFiftySixBytePad()
    {
        await using DnsCryptHarness harness = await DnsCryptHarness.StartAsync(40, false);
        DnsCryptForwarderClient client = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));

        // A 40-answer reply is truncated over UDP, so every call also sends one query over TCP.
        const int calls = 12;

        for (ushort id = 1; id <= calls; id++)
            await client.ForwardAsync(harness.Definition, BuildQuery(id), timeout.Token);

        int[] frames = harness.Relay.TcpFrameLengths;
        int plainLength = DnsMessageWriter.Write(BuildQuery(1)).Length;

        Assert.Equal(calls, frames.Length);

        foreach (int frame in frames)
        {
            // Section 5: the padded query is a multiple of 64 bytes and the pad, its 0x80
            // marker included, is 1 to 256 bytes. 68 bytes are envelope and MAC.
            int padded = frame - 68;
            Assert.Equal(0, padded % 64);
            Assert.InRange(padded - plainLength, 1, 256);
        }

        // With four equally likely pad lengths, twelve identical pads have a chance of 1 in
        // 4^11.
        Assert.True(frames.Distinct().Count() > 1, "Every TCP query used the same padded length.");
    }

    /// <summary>
    ///     Checks that a truncated discovery answer initiates TCP discovery before the encrypted
    ///     query succeeds.
    /// </summary>
    [Fact]
    public async Task ForwardAsync_WhenTheUdpCertificateReplyIsTruncated_FetchesTheCertificateOverTcp()
    {
        await using DnsCryptHarness harness = await DnsCryptHarness.StartAsync(
            1,
            false,
            RelayFaultEnum.TruncateFirstUdpReply
        );
        DnsCryptForwarderClient client = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

        DnsMessage response = await client.ForwardAsync(
            harness.Definition,
            BuildQuery(8),
            timeout.Token
        );

        // Section 12: the client asks over UDP "then, in case of failure, timeout or truncation,
        // over TCP". The TCP connection is the discovery; the encrypted query is answered over UDP.
        Assert.Single(response.Answers);
        Assert.Equal(1, harness.Relay.AcceptedTcpConnections);
    }

    /// <summary>
    ///     Checks that timing out on UDP discovery still permits certificate acquisition over TCP
    ///     and a successful answer.
    /// </summary>
    [Fact]
    public async Task ForwardAsync_WhenTheUdpCertificateQueryGetsNoReply_FetchesTheCertificateOverTcp()
    {
        await using DnsCryptHarness harness = await DnsCryptHarness.StartAsync(
            1,
            false,
            RelayFaultEnum.DropFirstUdpDatagram
        );
        DnsCryptForwarderClient client = new(null, TimeSpan.FromMilliseconds(300));
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

        DnsMessage response = await client.ForwardAsync(
            harness.Definition,
            BuildQuery(9),
            timeout.Token
        );

        Assert.Single(response.Answers);
        Assert.Equal(1, harness.Relay.AcceptedTcpConnections);
    }

    /// <summary>
    ///     Checks that the DNSCrypt stamp parser refuses a stamp for another protocol.
    /// </summary>
    [Fact]
    public void Parse_RejectsAStampWithTheWrongProtocolIdentifier()
    {
        ArrayBufferWriter<byte> buffer = new();
        buffer.GetSpan(1)[0] = 0x02;
        buffer.Advance(1);

        string stamp = "sdns://" + Base64Url.EncodeToString(buffer.WrittenSpan);

        Assert.Throws<FormatException>(() => DnsCryptStampParser.Parse(stamp));
    }
}
