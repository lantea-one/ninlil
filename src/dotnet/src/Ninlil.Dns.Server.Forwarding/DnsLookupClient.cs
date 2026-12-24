using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Forwarding.Clients;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding;

/// <summary>
///     Runs a single operator-selected upstream exchange using the forwarding transports.
///     The lookup has its own DoH connection to the address resolved for this request.
/// </summary>
internal sealed class DnsLookupClient(IEnumerable<IUpstreamForwarderClient> clients)
    : IDnsLookupClient
{
    private readonly Dictionary<
        UpstreamForwarderProtocolEnum,
        IUpstreamForwarderClient
    > byProtocol = clients.ToDictionary(client => client.Protocol);

    /// <inheritdoc />
    public async Task<DnsMessage> QueryAsync(
        UpstreamForwarderDefinition definition,
        DnsMessage query,
        bool tcpOnly,
        CancellationToken stoppingToken
    )
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(definition.Address);
        ArgumentNullException.ThrowIfNull(query);
        stoppingToken.ThrowIfCancellationRequested();

        DnsMessage reply;
        if (tcpOnly)
        {
            if (definition.Protocol != UpstreamForwarderProtocolEnum.Plain)
                throw new ArgumentException(
                    "TCP-only mode requires a plain DNS endpoint.",
                    nameof(definition)
                );
            reply = await PlainForwarderClient.QueryTcpAsync(definition, query, stoppingToken);
        }
        else if (definition.Protocol == UpstreamForwarderProtocolEnum.Https)
        {
            if (
                definition.DohUri is not { IsAbsoluteUri: true } uri
                || uri.Scheme != Uri.UriSchemeHttps
                || uri.Port != definition.Port
                || uri.UserInfo.Length != 0
                || uri.Fragment.Length != 0
            )
                throw new ArgumentException(
                    "A lookup requires an HTTPS URL matching the selected port.",
                    nameof(definition)
                );
            using HttpClient http = new(CreateHttpsHandler(definition));
            reply = await HttpsForwarderClient.ExchangeAsync(http, uri, query, true, stoppingToken);
        }
        else
            reply = await byProtocol[definition.Protocol]
                .ForwardAsync(definition, query, stoppingToken);

        if (
            !reply.IsResponse
            || reply.Opcode != DnsOpcodeEnum.Query
            || !ForwarderQueryMessage.IsReplyTo(query, reply)
        )
            throw new InvalidDataException(
                "The selected resolver did not answer the lookup question."
            );
        return reply;
    }

    /// <summary>Connects only to the resolved endpoint while TLS authenticates the original URI host.</summary>
    internal static SocketsHttpHandler CreateHttpsHandler(UpstreamForwarderDefinition definition)
    {
        IPEndPoint endpoint = new(definition.Address, definition.Port);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectCallback = async (_, stoppingToken) =>
            {
                Socket socket = new(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true,
                };
                try
                {
                    await socket.ConnectAsync(endpoint, stoppingToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
    }
}
