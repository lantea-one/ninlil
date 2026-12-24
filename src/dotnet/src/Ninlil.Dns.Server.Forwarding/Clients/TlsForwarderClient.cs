using System.Net.Security;
using System.Net.Sockets;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Forwarding;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Clients;

/// <summary>
///     This class forwards a query over DNS-over-TLS (RFC 7858): a new TCP and TLS connection per
///     query, with the same 2-byte length-prefixed framing as plain TCP. The forwarder's
///     certificate is validated against the operating system's trust store, for
///     <see cref="UpstreamForwarderDefinition.TlsHostName" /> when the definition names a host,
///     or for the forwarder's IP address otherwise. Validation is never disabled.
///     <para>
///         The query goes out with a new random message ID (RFC 5452 §9.2) and the reply must
///         carry that ID and repeat the question; otherwise the attempt fails with an
///         <see cref="InvalidDataException" />. The reply handed back carries the ID of the query
///         the caller passed in.
///     </para>
/// </summary>
public sealed class TlsForwarderClient : IUpstreamForwarderClient
{
    private readonly Uri proxy;
    private readonly Func<ushort> newMessageId;

    /// <summary>
    ///     This constructor builds a client that draws its message IDs from the cryptographic
    ///     random source.
    /// </summary>
    public TlsForwarderClient()
        : this((Func<ushort>)null) { }

    private TlsForwarderClient(Uri proxy)
        : this() => this.proxy = proxy;

    /// <summary>Creates a TLS forwarder that establishes its stream through SOCKS5.</summary>
    internal static TlsForwarderClient CreateProxied(Uri proxy) => new(proxy);

    /// <summary>
    ///     This constructor lets tests fix the message ID.
    /// </summary>
    /// <param name="newMessageId">
    ///     Returns the ID of each attempt; <see langword="null" /> uses
    ///     <see cref="ForwarderQueryMessage.NewRandomId" />.
    /// </param>
    internal TlsForwarderClient(Func<ushort> newMessageId)
    {
        this.newMessageId = newMessageId ?? ForwarderQueryMessage.NewRandomId;
    }

    /// <inheritdoc />
    public UpstreamForwarderProtocolEnum Protocol => UpstreamForwarderProtocolEnum.Tls;

    /// <inheritdoc />
    public async Task<DnsMessage> ForwardAsync(
        UpstreamForwarderDefinition definition,
        DnsMessage query,
        CancellationToken stoppingToken = default
    )
    {
        string targetHost = definition.TlsHostName ?? definition.Address.ToString();

        using NetworkStream stream = await ForwarderTcpConnection.OpenAsync(
            definition,
            proxy,
            stoppingToken
        );
        await using SslStream sslStream = new(stream, leaveInnerStreamOpen: true);

        await sslStream.AuthenticateAsClientAsync(
            new SslClientAuthenticationOptions { TargetHost = targetHost },
            stoppingToken
        );

        DnsMessage sent = ForwarderQueryMessage.WithId(query, newMessageId());
        byte[] queryBytes = DnsMessageWriter.Write(sent);
        byte[] responseBuffer = await ForwarderTcpFrame.ExchangeAsync(
            sslStream,
            queryBytes,
            stoppingToken
        );

        DnsMessage response = DnsMessageReader.Read(responseBuffer);

        if (response.Id != sent.Id || !ForwarderQueryMessage.IsReplyTo(sent, response))
            throw new InvalidDataException(
                "The forwarder's TLS response does not match the query that was sent."
            );

        response.Id = query.Id;

        return response;
    }
}
