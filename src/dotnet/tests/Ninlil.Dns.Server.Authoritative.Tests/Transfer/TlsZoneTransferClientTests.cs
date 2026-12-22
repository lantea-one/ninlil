using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Authoritative.Tests.Fakes;
using Ninlil.Dns.Server.Authoritative.Transfer;
using Ninlil.Dns.Server.Tsig;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Transfer;

/// <summary>
///     This class checks that <see cref="TlsZoneTransferClient" /> completes a TLS handshake with a
///     loopback listener and carries a transfer over it. The framing and result shapes are covered
///     by <see cref="ZoneTransferPullCodecTests" /> through <see cref="TcpZoneTransferClient" />, so
///     they are not repeated here.
/// </summary>
public class TlsZoneTransferClientTests
{
    private static readonly DnsName Zone = DnsName.Parse("example.test.");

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
        ) => throw new NotSupportedException("Not exercised -- this test uses no TSIG key.");

        /// <summary>Fails if the test uses the authenticated error-response path.</summary>
        public Task<DnsMessage> SignErrorResponseAsync(
            DnsMessage response,
            DnsTsigOptions requestTsig,
            TsigVerificationResult failure,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- this test uses no TSIG key.");

        /// <summary>Fails if the fixture is asked to verify an incoming signed request.</summary>
        public Task<TsigVerificationResult> VerifyAsync(
            byte[] rawMessage,
            int tsigRecordStartOffset,
            DnsMessage message,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- this test uses no TSIG key.");

        /// <summary>
        ///     Fails if the fixture is asked to sign the opening transfer response.
        /// </summary>
        public Task<DnsMessage> SignResponseAsync(
            DnsMessage message,
            string keyName,
            ushort originalId,
            byte[] requestMac,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- this test uses no TSIG key.");

        /// <summary>
        ///     Fails if the fixture is asked to sign a later frame in an authenticated transfer.
        /// </summary>
        public Task<DnsMessage> SignContinuationAsync(
            DnsMessage message,
            string keyName,
            ushort originalId,
            byte[] priorMac,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- this test uses no TSIG key.");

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
        ) => throw new NotSupportedException("Not exercised -- this test uses no TSIG key.");

        /// <summary>Fails if verification of a signed continuation becomes necessary.</summary>
        public Task<TsigVerificationResult> VerifyContinuationAsync(
            byte[] rawMessage,
            int tsigRecordStartOffset,
            DnsMessage message,
            byte[] priorMac,
            IReadOnlyList<byte[]> unsignedMessageBytesSincePriorTsig,
            string expectedKeyName,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException("Not exercised -- this test uses no TSIG key.");
    }

    /// <summary>
    ///     This method generates a throwaway, in-memory self-signed certificate for the fake
    ///     primary's TLS side -- <see cref="ZoneTransferClientOptions.ValidateServerCertificate" />
    ///     is set <see langword="false" /> on the client side below rather than trying to get this
    ///     test process to trust it, the same documented escape hatch a real homelab
    ///     operator would use for an untrusted primary. The certificate is exported and re-imported
    ///     so its private key is a persisted one: Schannel (Windows) cannot use the ephemeral key
    ///     of <see cref="CertificateRequest.CreateSelfSigned" /> for a server handshake.
    /// </summary>
    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        CertificateRequest request = new(
            "CN=localhost",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        using X509Certificate2 ephemeral = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddMinutes(5)
        );
        return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pfx), null);
    }

    /// <summary>An untrusted primary cannot supply a TLS serial or trigger a plaintext retry.</summary>
    [Fact]
    public async Task QuerySoaSerialAsync_WithAnUntrustedTlsPrimary_RejectsItWithoutQueryingUdp()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        using X509Certificate2 certificate = CreateSelfSignedCertificate();
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        using UdpClient plainPort = new(new IPEndPoint(IPAddress.Loopback, 0));
        TlsZoneTransferClient client = new(
            new NoOpTsigService(),
            new StaticOptionsMonitor<ZoneTransferClientOptions>(
                new()
                {
                    PrimaryPort = ((IPEndPoint)plainPort.Client.LocalEndPoint).Port,
                    PrimaryTlsPort = ((IPEndPoint)listener.LocalEndpoint).Port,
                    SoaQueryTimeout = TimeSpan.FromSeconds(1),
                }
            )
        );
        Task<uint?> probe = client.QuerySoaSerialAsync(
            IPAddress.Loopback,
            Zone,
            null,
            timeout.Token
        );
        Task<TcpClient> acceptance = listener.AcceptTcpClientAsync(timeout.Token).AsTask();
        await Task.WhenAny(acceptance, probe);
        Assert.True(
            acceptance.IsCompletedSuccessfully,
            "The primary must receive a TLS connection."
        );
        using TcpClient accepted = await acceptance;
        await using SslStream stream = new(accepted.GetStream());
        try
        {
            await stream.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions { ServerCertificate = certificate },
                timeout.Token
            );
            Assert.Equal(0, await stream.ReadAsync(new byte[1], timeout.Token));
        }
        catch (Exception exception)
            when (exception is IOException or System.Security.Authentication.AuthenticationException
            )
        {
            // The client can send its rejection before the server returns from the handshake.
        }
        Assert.Null(await probe);
        Assert.Equal(0, plainPort.Available);
    }

    /// <summary>
    ///     Exercises serial lookup and zone transfer over the configured TLS endpoint and confirms
    ///     the plain DNS endpoint receives no request.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransferClient_OverTls_ReadsTheSerialOrPullsTheTransfer(bool probe)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        using X509Certificate2 certificate = CreateSelfSignedCertificate();

        using UdpClient plainPort = new(new IPEndPoint(IPAddress.Loopback, 0));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Task serving = Task.Run(async () =>
        {
            using TcpClient accepted = await listener.AcceptTcpClientAsync(cts.Token);
            await using SslStream sslStream = new(
                accepted.GetStream(),
                leaveInnerStreamOpen: false
            );
            await sslStream.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions { ServerCertificate = certificate },
                cts.Token
            );

            byte[] queryLengthPrefix = new byte[2];
            await sslStream.ReadExactlyAsync(queryLengthPrefix, cts.Token);
            byte[] queryBytes = new byte[(queryLengthPrefix[0] << 8) | queryLengthPrefix[1]];
            await sslStream.ReadExactlyAsync(queryBytes, cts.Token);
            DnsMessage query = DnsMessageReader.Read(queryBytes);

            DnsMessage response = new()
            {
                Id = query.Id,
                IsResponse = true,
                Opcode = DnsOpcodeEnum.Query,
                ResponseCode = DnsResponseCodeEnum.NoError,
                Questions = { query.Questions[0] },
                Answers =
                {
                    new DnsResourceRecord(
                        Zone,
                        DnsResourceRecordTypeEnum.Soa,
                        DnsClassEnum.Internet,
                        3600,
                        DnsRecordDataCodecRegistry.Encode(
                            DnsResourceRecordTypeEnum.Soa,
                            new SoaRecordData(DnsName.Root, DnsName.Root, 10, 0, 0, 0, 0)
                        )
                    ),
                },
            };

            byte[] responseBytes = DnsMessageWriter.Write(response);
            byte[] responseLengthPrefix =
            [
                (byte)(responseBytes.Length >> 8),
                (byte)responseBytes.Length,
            ];
            await sslStream.WriteAsync(responseLengthPrefix, cts.Token);
            await sslStream.WriteAsync(responseBytes, cts.Token);
        });

        TlsZoneTransferClient client = new(
            new NoOpTsigService(),
            new StaticOptionsMonitor<ZoneTransferClientOptions>(
                new ZoneTransferClientOptions
                {
                    PrimaryTlsPort = port,
                    PrimaryPort = ((IPEndPoint)plainPort.Client.LocalEndPoint).Port,
                    SoaQueryTimeout = TimeSpan.FromSeconds(1),
                    ConnectTimeout = TimeSpan.FromSeconds(5),
                    ReadTimeout = TimeSpan.FromSeconds(5),
                    ValidateServerCertificate = false,
                }
            )
        );

        if (probe)
        {
            Assert.Equal(
                (uint)10,
                await client.QuerySoaSerialAsync(IPAddress.Loopback, Zone, null, cts.Token)
            );
            Assert.Equal(0, plainPort.Available);
        }
        else
        {
            ZoneTransferPullResult result = await client.PullAsync(
                IPAddress.Loopback,
                Zone,
                10,
                null,
                cts.Token
            );

            Assert.True(result.Succeeded, result.FailureReason);
            Assert.True(result.IsAlreadyCurrent);
            Assert.Equal((uint)10, result.FinalSerial);
        }
        await serving;
    }

    /// <summary>A primary that closes during the handshake must produce a TLS failure result.</summary>
    [Fact]
    public async Task PullAsync_AgainstAPlainTcpListenerNotSpeakingTls_FailsTheHandshakeCleanly()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        TlsZoneTransferClient client = new(
            new NoOpTsigService(),
            new StaticOptionsMonitor<ZoneTransferClientOptions>(
                new() { PrimaryTlsPort = ((IPEndPoint)listener.LocalEndpoint).Port }
            )
        );

        // The connection and the handshake share a timeout setting. Use the normal connection
        // budget and end the handshake from the peer once the client starts speaking TLS.
        Task<ZoneTransferPullResult> pull = client.PullAsync(
            IPAddress.Loopback,
            Zone,
            null,
            null,
            timeout.Token
        );
        using TcpClient accepted = await listener.AcceptTcpClientAsync(timeout.Token);
        byte[] recordType = new byte[1];
        await accepted.GetStream().ReadExactlyAsync(recordType, timeout.Token);
        Assert.Equal(22, recordType[0]); // TLS Handshake content type (RFC 8446 §5.1).
        accepted.Client.Shutdown(SocketShutdown.Send);

        ZoneTransferPullResult result = await pull;
        Assert.False(result.Succeeded);
        Assert.Contains("handshake", result.FailureReason, StringComparison.OrdinalIgnoreCase);
    }
}
