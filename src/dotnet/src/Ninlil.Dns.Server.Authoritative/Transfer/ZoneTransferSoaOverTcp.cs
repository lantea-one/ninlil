using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Tsig;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Transfer;

/// <summary>
///     Asks a primary for its SOA over TCP or TLS. Both transports use length-prefixed
///     DNS messages and verify a signed answer against this stream's request MAC.
/// </summary>
internal static class ZoneTransferSoaOverTcp
{
    /// <summary>Opens the configured transport and reads one SOA answer within the probe deadlines.</summary>
    public static async Task<uint?> QueryAsync(
        IPAddress primaryAddress,
        DnsName zoneName,
        string tsigKeyName,
        ZoneTransferClientOptions settings,
        bool useTls,
        ITsigService tsigService,
        ILogger logger,
        CancellationToken stoppingToken
    )
    {
        DnsMessage query = await ZoneTransferPullCodec.BuildSoaQueryAsync(
            zoneName,
            ZoneTransferPullCodec.NewMessageId(),
            tsigKeyName,
            tsigService,
            stoppingToken
        );
        using TcpClient client = new(primaryAddress.AddressFamily);
        try
        {
            using CancellationTokenSource connect = CancellationTokenSource.CreateLinkedTokenSource(
                stoppingToken
            );
            connect.CancelAfter(settings.ConnectTimeout);
            await client.ConnectAsync(
                primaryAddress,
                useTls ? settings.PrimaryTlsPort : settings.PrimaryPort,
                connect.Token
            );
            await using SslStream tls = useTls
                ? TlsZoneTransferClient.CreateTlsStream(client, settings.ValidateServerCertificate)
                : null;
            if (tls is not null)
                await tls.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = primaryAddress.ToString() },
                    connect.Token
                );

            Stream stream = (Stream)tls ?? client.GetStream();
            using CancellationTokenSource exchange =
                CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            exchange.CancelAfter(settings.SoaQueryTimeout);
            await ZoneTransferPullCodec.WriteFramedMessageAsync(
                stream,
                DnsMessageWriter.Write(query),
                exchange.Token
            );
            return await ZoneTransferPullCodec.ReadStreamSoaSerialAsync(
                stream,
                primaryAddress,
                query,
                tsigKeyName,
                tsigService,
                logger,
                exchange.Token
            );
        }
        catch (Exception exception) when (ZoneTransferPullCodec.IsSoaExchangeFailure(exception))
        {
            stoppingToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
