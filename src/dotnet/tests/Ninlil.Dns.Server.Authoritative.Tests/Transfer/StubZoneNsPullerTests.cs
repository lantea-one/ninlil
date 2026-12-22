using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Authoritative.Transfer;
using Ninlil.Dns.Server.Tsig;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Transfer;

/// <summary>
///     This class tests <see cref="StubZoneNsPuller" />, the NS query a
///     <see cref="ZoneTypeEnum.Stub" /> zone's refresh uses, against a loopback UDP listener (and a TCP
///     listener for the truncation fallback) acting as the primary.
/// </summary>
public class StubZoneNsPullerTests
{
    private static readonly DnsName Zone = DnsName.Parse("stub.test.");

    /// <summary>
    ///     This constant is how many TCP and UDP port pairs <see cref="BindTcpAndUdpOnOnePort" />
    ///     tries before it throws the last UDP bind failure.
    /// </summary>
    private const int PortSearchLimit = 2000;

    /// <summary>
    ///     Supplies the TSIG dependency for an unsigned transfer fixture and fails if the test
    ///     invokes a signed path.
    /// </summary>
    private sealed class NoOpTsigService : ITsigService
    {
        /// <summary>
        ///     Fails if an unsigned test unexpectedly asks the fixture to sign a request.
        /// </summary>
        public Task<DnsMessage> SignAsync(
            DnsMessage message,
            string keyName,
            ushort originalId,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- every test here uses no TSIG key.");

        /// <summary>Fails if the test uses the authenticated error-response path.</summary>
        public Task<DnsMessage> SignErrorResponseAsync(
            DnsMessage response,
            DnsTsigOptions requestTsig,
            TsigVerificationResult failure,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- every test here uses no TSIG key.");

        /// <summary>Fails if the fixture is asked to verify an incoming signed request.</summary>
        public Task<TsigVerificationResult> VerifyAsync(
            byte[] rawMessage,
            int tsigRecordStartOffset,
            DnsMessage message,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- every test here uses no TSIG key.");

        /// <summary>
        ///     Fails if the fixture is asked to sign the opening transfer response.
        /// </summary>
        public Task<DnsMessage> SignResponseAsync(
            DnsMessage message,
            string keyName,
            ushort originalId,
            byte[] requestMac,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- every test here uses no TSIG key.");

        /// <summary>
        ///     Fails if the fixture is asked to sign a later frame in an authenticated transfer.
        /// </summary>
        public Task<DnsMessage> SignContinuationAsync(
            DnsMessage message,
            string keyName,
            ushort originalId,
            byte[] priorMac,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- every test here uses no TSIG key.");

        /// <summary>
        ///     Fails if verification of an authenticated opening response becomes necessary.
        /// </summary>
        public Task<TsigVerificationResult> VerifyResponseAsync(
            byte[] rawMessage,
            int tsigRecordStartOffset,
            DnsMessage message,
            byte[] requestMac,
            string expectedKeyName,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- every test here uses no TSIG key.");

        /// <summary>Fails if verification of a signed continuation becomes necessary.</summary>
        public Task<TsigVerificationResult> VerifyContinuationAsync(
            byte[] rawMessage,
            int tsigRecordStartOffset,
            DnsMessage message,
            byte[] priorMac,
            IReadOnlyList<byte[]> unsignedMessageBytesSincePriorTsig,
            string expectedKeyName,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- every test here uses no TSIG key.");
    }

    private static DnsResourceRecord NsRecord(string nameServer) =>
        new(
            Zone,
            DnsResourceRecordTypeEnum.NS,
            DnsClassEnum.Internet,
            3600,
            DnsRecordDataCodecRegistry.Encode(
                DnsResourceRecordTypeEnum.NS,
                new NsRecordData(DnsName.Parse(nameServer))
            )
        );

    private static DnsResourceRecord ARecord(string name, string address) =>
        new(
            DnsName.Parse(name),
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            300,
            DnsRecordDataCodecRegistry.Encode(
                DnsResourceRecordTypeEnum.A,
                new ARecordData(IPAddress.Parse(address))
            )
        );

    /// <summary>
    ///     This method starts a real loopback UDP "primary": it receives one query and
    ///     replies with a single, hand-built response, letting each test control every field that
    ///     matters (identifier, response code, truncation, answer/additional content) precisely.
    /// </summary>
    private static Task<int> StartFakeUdpPrimaryAsync(
        Func<DnsMessage, DnsMessage> buildResponse,
        CancellationToken stoppingToken
    )
    {
        // Deliberately not scoped with "using": this listener must stay alive for the rest of the
        // test's run, well past this method's return, so it cannot be disposed here -- the
        // background receive loop below (and, in one test, an explicit Dispose once that test is
        // done with it) owns its lifetime instead, the same shape ZoneTransferPullCodecTests's own
        // StartFakePrimaryAsync already establishes for its TcpListener.
        UdpClient listener = new(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)listener.Client.LocalEndPoint).Port;

        _ = Task.Run(
            async () =>
            {
                try
                {
                    UdpReceiveResult received = await listener.ReceiveAsync(stoppingToken);
                    DnsMessage query = DnsMessageReader.Read(received.Buffer);
                    DnsMessage response = buildResponse(query);
                    byte[] responseBytes = DnsMessageWriter.Write(response);
                    await listener.SendAsync(responseBytes, received.RemoteEndPoint, stoppingToken);
                }
                catch (Exception exception)
                    when (exception is OperationCanceledException or ObjectDisposedException)
                {
                    // Expected once the test itself ends and stoppingToken cancels, or a test that
                    // does not expect any reply at all runs to completion first.
                }
            },
            stoppingToken
        );

        return Task.FromResult(port);
    }

    /// <summary>
    ///     Collects the authority name server records and their glue from a successful UDP
    ///     response.
    /// </summary>
    [Fact]
    public async Task PullNsRecordsAsync_AnUnsignedUdpResponse_ReturnsTheNsAndGlueRecords()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        int port = await StartFakeUdpPrimaryAsync(
            query =>
            {
                DnsMessage response = new()
                {
                    Id = query.Id,
                    IsResponse = true,
                    Opcode = DnsOpcodeEnum.Query,
                    ResponseCode = DnsResponseCodeEnum.NoError,
                    Questions = { query.Questions[0] },
                };
                response.Answers.Add(NsRecord("ns1.stub.test."));
                response.Answers.Add(NsRecord("ns2.stub.test."));
                response.AdditionalRecords.Add(ARecord("ns1.stub.test.", "203.0.113.50"));

                return response;
            },
            cts.Token
        );

        StubZoneNsPullResult result = await StubZoneNsPuller.PullNsRecordsAsync(
            IPAddress.Loopback,
            Zone,
            tsigKeyName: null,
            primaryPort: port,
            udpTimeout: TimeSpan.FromSeconds(5),
            tcpConnectTimeout: TimeSpan.FromSeconds(5),
            tcpReadTimeout: TimeSpan.FromSeconds(5),
            tsigService: new NoOpTsigService(),
            stoppingToken: cts.Token
        );

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.Records.Count);
        Assert.Equal(
            2,
            result.Records.Count(record => record.Type == DnsResourceRecordTypeEnum.NS)
        );
        Assert.Single(result.Records, record => record.Type == DnsResourceRecordTypeEnum.A);
    }

    /// <summary>
    ///     Retries over TCP after a truncated UDP response and returns the complete name server
    ///     result.
    /// </summary>
    [Fact]
    public async Task PullNsRecordsAsync_ATruncatedUdpResponse_FallsBackToTcpAndSucceeds()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));

        // PullNsRecordsAsync's TCP fallback reuses the same primaryPort number its
        // initial UDP query targeted -- like a real dual-stack primary answering both UDP
        // and TCP on the same well-known port. UDP and TCP occupy independent port namespaces, so
        // one number can be bound by both a TcpListener and a UdpClient at once.
        (TcpListener Tcp, UdpClient Udp, int Port) pair = BindTcpAndUdpOnOnePort();
        TcpListener tcpListener = pair.Tcp;
        using UdpClient udpListener = pair.Udp;
        int sharedPort = pair.Port;

        _ = Task.Run(
            async () =>
            {
                using TcpClient accepted = await tcpListener.AcceptTcpClientAsync(cts.Token);
                await using NetworkStream stream = accepted.GetStream();

                byte[] queryLengthPrefix = new byte[2];
                await stream.ReadExactlyAsync(queryLengthPrefix, cts.Token);
                byte[] queryBytes = new byte[(queryLengthPrefix[0] << 8) | queryLengthPrefix[1]];
                await stream.ReadExactlyAsync(queryBytes, cts.Token);
                DnsMessage query = DnsMessageReader.Read(queryBytes);

                DnsMessage response = new()
                {
                    Id = query.Id,
                    IsResponse = true,
                    Opcode = DnsOpcodeEnum.Query,
                    ResponseCode = DnsResponseCodeEnum.NoError,
                    Questions = { query.Questions[0] },
                };
                response.Answers.Add(NsRecord("ns1.stub.test."));

                byte[] responseBytes = DnsMessageWriter.Write(response);
                byte[] responseLengthPrefix =
                [
                    (byte)(responseBytes.Length >> 8),
                    (byte)responseBytes.Length,
                ];
                await stream.WriteAsync(responseLengthPrefix, cts.Token);
                await stream.WriteAsync(responseBytes, cts.Token);
            },
            cts.Token
        );

        _ = Task.Run(
            async () =>
            {
                UdpReceiveResult received = await udpListener.ReceiveAsync(cts.Token);
                DnsMessage query = DnsMessageReader.Read(received.Buffer);
                DnsMessage truncatedResponse = new()
                {
                    Id = query.Id,
                    IsResponse = true,
                    IsTruncated = true,
                    Opcode = DnsOpcodeEnum.Query,
                    ResponseCode = DnsResponseCodeEnum.NoError,
                    Questions = { query.Questions[0] },
                };
                byte[] responseBytes = DnsMessageWriter.Write(truncatedResponse);
                await udpListener.SendAsync(responseBytes, received.RemoteEndPoint, cts.Token);
            },
            cts.Token
        );

        StubZoneNsPullResult result = await StubZoneNsPuller.PullNsRecordsAsync(
            IPAddress.Loopback,
            Zone,
            tsigKeyName: null,
            primaryPort: sharedPort,
            udpTimeout: TimeSpan.FromSeconds(5),
            tcpConnectTimeout: TimeSpan.FromSeconds(5),
            tcpReadTimeout: TimeSpan.FromSeconds(5),
            tsigService: new NoOpTsigService(),
            stoppingToken: cts.Token
        );

        tcpListener.Stop();

        Assert.True(result.Succeeded);
        Assert.Single(result.Records);
        Assert.Equal(DnsResourceRecordTypeEnum.NS, result.Records[0].Type);
    }

    /// <summary>
    ///     Reports the TCP fallback failure when the truncated reply cannot be retried on a
    ///     listener.
    /// </summary>
    [Fact]
    public async Task PullNsRecordsAsync_ATruncatedUdpResponseWithNoTcpListener_ReturnsFailure()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        int port = await StartFakeUdpPrimaryAsync(
            query => new DnsMessage
            {
                Id = query.Id,
                IsResponse = true,
                IsTruncated = true,
                Opcode = DnsOpcodeEnum.Query,
                ResponseCode = DnsResponseCodeEnum.NoError,
                Questions = { query.Questions[0] },
            },
            cts.Token
        );

        StubZoneNsPullResult result = await StubZoneNsPuller.PullNsRecordsAsync(
            IPAddress.Loopback,
            Zone,
            tsigKeyName: null,
            primaryPort: port,
            udpTimeout: TimeSpan.FromSeconds(5),
            tcpConnectTimeout: TimeSpan.FromSeconds(2),
            tcpReadTimeout: TimeSpan.FromSeconds(2),
            tsigService: new NoOpTsigService(),
            stoppingToken: cts.Token
        );

        Assert.False(result.Succeeded);
        Assert.Contains("TCP", result.FailureReason);
    }

    /// <summary>
    ///     Rejects an NS reply whose message identifier differs from the query identifier.
    /// </summary>
    [Fact]
    public async Task PullNsRecordsAsync_AMismatchedResponseIdentifier_ReturnsFailure()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        int port = await StartFakeUdpPrimaryAsync(
            query => new DnsMessage
            {
                // Deliberately wrong -- never the query's id -- simulating a spoofed or
                // stale response arriving on the same socket.
                Id = unchecked((ushort)(query.Id + 1)),
                IsResponse = true,
                Opcode = DnsOpcodeEnum.Query,
                ResponseCode = DnsResponseCodeEnum.NoError,
                Questions = { query.Questions[0] },
                Answers = { NsRecord("ns1.stub.test.") },
            },
            cts.Token
        );

        StubZoneNsPullResult result = await StubZoneNsPuller.PullNsRecordsAsync(
            IPAddress.Loopback,
            Zone,
            tsigKeyName: null,
            primaryPort: port,
            udpTimeout: TimeSpan.FromSeconds(5),
            tcpConnectTimeout: TimeSpan.FromSeconds(5),
            tcpReadTimeout: TimeSpan.FromSeconds(5),
            tsigService: new NoOpTsigService(),
            stoppingToken: cts.Token
        );

        Assert.False(result.Succeeded);
        Assert.Contains("identifier", result.FailureReason);
    }

    /// <summary>Keeps a refused result from being interpreted as usable stub zone data.</summary>
    [Fact]
    public async Task PullNsRecordsAsync_ANonSuccessResponseCode_ReturnsFailure()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        int port = await StartFakeUdpPrimaryAsync(
            query => new DnsMessage
            {
                Id = query.Id,
                IsResponse = true,
                Opcode = DnsOpcodeEnum.Query,
                ResponseCode = DnsResponseCodeEnum.Refused,
                Questions = { query.Questions[0] },
            },
            cts.Token
        );

        StubZoneNsPullResult result = await StubZoneNsPuller.PullNsRecordsAsync(
            IPAddress.Loopback,
            Zone,
            tsigKeyName: null,
            primaryPort: port,
            udpTimeout: TimeSpan.FromSeconds(5),
            tcpConnectTimeout: TimeSpan.FromSeconds(5),
            tcpReadTimeout: TimeSpan.FromSeconds(5),
            tsigService: new NoOpTsigService(),
            stoppingToken: cts.Token
        );

        Assert.False(result.Succeeded);
        Assert.Contains("Refused", result.FailureReason);
    }

    /// <summary>
    ///     Reports a failed pull when the test cannot contact any configured primary.
    /// </summary>
    [Fact]
    public async Task PullNsRecordsAsync_NoPrimaryReachable_ReturnsFailure()
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));

        // A real, bound-but-silent UDP socket standing in for "nobody answers" -- simpler and
        // more portable across sandboxes than relying on a closed port's ICMP
        // port-unreachable behavior, which differs across platforms/firewalls.
        using UdpClient silentSocket = new(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)silentSocket.Client.LocalEndPoint).Port;

        StubZoneNsPullResult result = await StubZoneNsPuller.PullNsRecordsAsync(
            IPAddress.Loopback,
            Zone,
            tsigKeyName: null,
            primaryPort: port,
            udpTimeout: TimeSpan.FromMilliseconds(300),
            tcpConnectTimeout: TimeSpan.FromSeconds(2),
            tcpReadTimeout: TimeSpan.FromSeconds(2),
            tsigService: new NoOpTsigService(),
            stoppingToken: cts.Token
        );

        Assert.False(result.Succeeded);
    }

    /// <summary>
    ///     This method starts a TCP listener on an OS-assigned loopback port and binds a UDP
    ///     socket to the same number, so the pair stays held until the test is done. When the UDP
    ///     bind fails, it moves on to the next TCP port, up to <see cref="PortSearchLimit" />
    ///     times: another program can hold the number for UDP, and Windows excludes some ranges
    ///     for UDP only (WSAEACCES). The OS hands out port-0 ports in sequence, so an excluded
    ///     range of several hundred ports makes every attempt inside it fail, and the limit has to
    ///     be above its size.
    /// </summary>
    private static (TcpListener Tcp, UdpClient Udp, int Port) BindTcpAndUdpOnOnePort()
    {
        for (int attempt = 1; ; attempt++)
        {
            TcpListener tcp = new(IPAddress.Loopback, 0);
            tcp.Start();
            int port = ((IPEndPoint)tcp.LocalEndpoint).Port;

            try
            {
                return (tcp, new UdpClient(new IPEndPoint(IPAddress.Loopback, port)), port);
            }
            catch (SocketException) when (attempt < PortSearchLimit)
            {
                tcp.Stop();
            }
        }
    }
}
