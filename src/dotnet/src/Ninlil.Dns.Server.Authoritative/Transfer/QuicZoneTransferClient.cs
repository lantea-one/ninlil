using System.Net;
using System.Net.Quic;
using System.Net.Security;
using System.Runtime.Versioning;
using System.Security.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Transport;
using Ninlil.Dns.Server.Tsig;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Transfer;

/// <summary>
///     This class implements <see cref="IZoneTransferClient" /> over QUIC (DNS-over-QUIC, RFC
///     9250), giving the same confidentiality as <see cref="TlsZoneTransferClient" />. The query
///     goes on one bidirectional stream and every response message comes back on it, as RFC
///     9250 §4.2 allows for zone transfers. It needs the native <c>libmsquic</c> library, like
///     <c>DnsOverQuicListener</c>; <see cref="PullAsync" /> checks
///     <see cref="QuicConnection.IsSupported" />. The SOA check uses a separate QUIC query stream.
///     <para>
///         Every message on a QUIC connection has ID 0 (RFC 9250 §4.2.1), so the query is sent
///         with ID 0 and signed with original ID 0 (the TSIG MAC covers the ID as sent, RFC
///         8945 §4.3). A response message with another ID ends the pull with a failure; the
///         primary treats a non-zero ID as a protocol error and closes the connection.
///     </para>
/// </summary>
/// <param name="tsigService">The service used to sign requests and verify responses.</param>
/// <param name="options">
///     The port, timeouts and certificate check, read through
///     <see cref="IOptionsMonitor{TOptions}" /> on every pull.
/// </param>
/// <param name="logger">
///     The logger for the reason an unsigned or wrongly signed SOA answer is ignored. Optional.
/// </param>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("windows")]
public class QuicZoneTransferClient(
    ITsigService tsigService,
    IOptionsMonitor<ZoneTransferClientOptions> options,
    ILogger<QuicZoneTransferClient> logger = null
) : IZoneTransferClient
{
    /// <summary>
    ///     This constant contains the DNS-over-QUIC ALPN token from RFC 9250 §4.1, which zone
    ///     transfers over QUIC also use.
    /// </summary>
    private static readonly SslApplicationProtocol DoqApplicationProtocol = new("doq");

    /// <summary>
    ///     This constant contains the message ID of every DNS-over-QUIC message (RFC 9250
    ///     §4.2.1): the query's ID, its TSIG original ID and the ID each response must carry.
    /// </summary>
    private const ushort QuicMessageId = 0;

    /// <inheritdoc />
    public ZoneTransferTransportEnum Transport => ZoneTransferTransportEnum.Quic;

    /// <inheritdoc />
    public async Task<uint?> QuerySoaSerialAsync(
        IPAddress primaryAddress,
        DnsName zoneName,
        string tsigKeyName,
        CancellationToken stoppingToken = default
    )
    {
        stoppingToken.ThrowIfCancellationRequested();
        if (QuicRuntime.IsBlocked || !QuicConnection.IsSupported)
            return null;
        ZoneTransferClientOptions settings = options.CurrentValue;
        DnsMessage query = await ZoneTransferPullCodec.BuildSoaQueryAsync(
            zoneName,
            QuicMessageId,
            tsigKeyName,
            tsigService,
            stoppingToken
        );
        try
        {
            using CancellationTokenSource connect = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken
            );
            connect.CancelAfter(settings.ConnectTimeout);
            await using QuicConnection connection = await QuicConnection.ConnectAsync(
                ConnectionOptions(primaryAddress, settings),
                connect.Token
            );
            using CancellationTokenSource exchange =
                CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            exchange.CancelAfter(settings.SoaQueryTimeout);
            await using QuicStream stream = await connection.OpenOutboundStreamAsync(
                QuicStreamType.Bidirectional,
                exchange.Token
            );
            await ZoneTransferPullCodec.WriteFramedMessageAsync(
                stream,
                DnsMessageWriter.Write(query),
                exchange.Token
            );
            await CompleteQueryAsync(stream, primaryAddress, exchange.Token);
            uint? serial = await ZoneTransferPullCodec.ReadStreamSoaSerialAsync(
                stream,
                primaryAddress,
                query,
                tsigKeyName,
                tsigService,
                logger,
                exchange.Token
            );
            // An ordinary SOA exchange carries one answer followed by the server's FIN (RFC 9250 §4.2).
            return serial.HasValue && await stream.ReadAsync(new byte[1], exchange.Token) == 0
                ? serial
                : null;
        }
        catch (Exception exception) when (ZoneTransferPullCodec.IsSoaExchangeFailure(exception))
        {
            stoppingToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static QuicClientConnectionOptions ConnectionOptions(
        IPAddress primaryAddress,
        ZoneTransferClientOptions settings
    )
    {
        return new QuicClientConnectionOptions()
        {
            RemoteEndPoint = new IPEndPoint(primaryAddress, settings.PrimaryQuicPort),
            DefaultCloseErrorCode = 0,
            DefaultStreamErrorCode = 0,
            ClientAuthenticationOptions = new SslClientAuthenticationOptions
            {
                ApplicationProtocols = [DoqApplicationProtocol],
                TargetHost = primaryAddress.ToString(),
                // See ZoneTransferClientOptions.ValidateServerCertificate.
                RemoteCertificateValidationCallback = settings.ValidateServerCertificate
                    ? null
                    : (_, _, _, _) => true,
            },
        };
    }

    private async Task CompleteQueryAsync(
        QuicStream stream,
        IPAddress primaryAddress,
        CancellationToken stoppingToken
    )
    {
        // RFC 9250 §4.2: the client MUST close its write side after the query, so the write
        // is always attempted. Only its failure is tolerated: a primary may answer and drop
        // the stream without reading this end of stream, and its STOP_SENDING (RFC 9000
        // §3.5) then fails the write although the answer is on its way. That is safe because
        // the query is already written and the response read below decides: it reports an
        // absent or incomplete answer as a failure.
        try
        {
            await stream.WriteAsync(
                ReadOnlyMemory<byte>.Empty,
                completeWrites: true,
                stoppingToken
            );
        }
        catch (QuicException exception)
        {
            logger?.LogDebug(
                exception,
                "Primary {Primary} stopped reading the QUIC stream before the end of stream was sent; reading the response anyway.",
                primaryAddress
            );
        }
    }

    /// <inheritdoc />
    public async Task<ZoneTransferPullResult> PullAsync(
        IPAddress primaryAddress,
        DnsName zoneName,
        uint? currentSerial,
        string tsigKeyName,
        CancellationToken stoppingToken = default
    )
    {
        if (QuicRuntime.IsBlocked || !QuicConnection.IsSupported)
            return ZoneTransferPullResult.Failure(
                "QUIC is not supported on this platform -- libmsquic (and, on Linux, OpenSSL) must be installed."
            );

        DnsMessage query = ZoneTransferPullCodec.BuildTransferQuery(
            zoneName,
            currentSerial,
            QuicMessageId
        );

        if (!string.IsNullOrEmpty(tsigKeyName))
            query = await tsigService.SignAsync(query, tsigKeyName, QuicMessageId, stoppingToken);

        // The request MAC the first response chains from (see TcpZoneTransferClient).
        byte[] requestMac = query.Tsig?.Mac;
        byte[] queryBytes = DnsMessageWriter.Write(query);

        ZoneTransferClientOptions settings = options.CurrentValue;
        QuicConnection connection;

        try
        {
            using CancellationTokenSource connect = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken
            );
            connect.CancelAfter(settings.ConnectTimeout);
            connection = await QuicConnection.ConnectAsync(
                ConnectionOptions(primaryAddress, settings),
                connect.Token
            );
        }
        catch (Exception exception)
            when (exception
                    is QuicException
                        or AuthenticationException
                        or OperationCanceledException
                        or TimeoutException
            )
        {
            return ZoneTransferPullResult.Failure(
                $"Could not establish a QUIC connection to primary {primaryAddress}: {exception.Message}"
            );
        }

        await using (connection)
        {
            await using QuicStream stream = await connection.OpenOutboundStreamAsync(
                QuicStreamType.Bidirectional,
                stoppingToken
            );

            await ZoneTransferPullOverStream.WriteQueryAsync(stream, queryBytes, stoppingToken);

            await OnQueryWrittenAsync(stream, stoppingToken);

            await CompleteQueryAsync(stream, primaryAddress, stoppingToken);

            try
            {
                return await ZoneTransferPullOverStream.ReadResponsesAsync(
                    stream,
                    tsigKeyName,
                    requestMac,
                    currentSerial,
                    tsigService,
                    options.CurrentValue.ReadTimeout,
                    stoppingToken,
                    QuicMessageId
                );
            }
            catch (QuicException exception)
            {
                // The primary reset the stream or closed the connection mid-answer.
                return ZoneTransferPullResult.Failure(
                    $"Reading the transfer response failed: {exception.Message}"
                );
            }
        }
    }

    /// <summary>
    ///     This method runs after the query is written and before the client ends its side of the
    ///     stream. It does nothing; a test subclass in the test assembly (visible through
    ///     InternalsVisibleTo) overrides it to hold the end of stream back
    ///     until the primary has stopped reading, which a real primary does at a time the client
    ///     cannot choose.
    /// </summary>
    /// <param name="stream">The stream the query was written to.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    internal virtual Task OnQueryWrittenAsync(QuicStream stream, CancellationToken stoppingToken) =>
        Task.CompletedTask;
}
