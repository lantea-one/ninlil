using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Ninlil.Dns.Server.Core.Forwarding;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Clients;

/// <summary>
///     Opens the stream used for plain TCP or TLS forwarding. With a SOCKS5 proxy, the
///     upstream host or address is sent in CONNECT and only the proxy is contacted locally.
/// </summary>
internal static class ForwarderTcpConnection
{
    /// <summary>Opens a connected stream owned by the caller and negotiates CONNECT when a proxy is supplied.</summary>
    public static async Task<NetworkStream> OpenAsync(
        UpstreamForwarderDefinition definition,
        Uri proxy,
        CancellationToken stoppingToken
    )
    {
        Socket socket = proxy is null
            ? new Socket(definition.Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            : new Socket(SocketType.Stream, ProtocolType.Tcp);
        NetworkStream stream = null;
        try
        {
            socket.NoDelay = true;
            if (proxy is null)
                await socket.ConnectAsync(definition.Address, definition.Port, stoppingToken);
            else
                await socket.ConnectAsync(proxy.IdnHost, proxy.Port, stoppingToken);

            stream = new NetworkStream(socket, ownsSocket: true);
            if (proxy is not null)
                await ConnectThroughProxyAsync(stream, definition, stoppingToken);

            return stream;
        }
        catch
        {
            if (stream is null)
                socket.Dispose();
            else
                stream.Dispose();
            throw;
        }
    }

    private static async Task ConnectThroughProxyAsync(
        Stream stream,
        UpstreamForwarderDefinition definition,
        CancellationToken stoppingToken
    )
    {
        // RFC 1928 §3: offer only the anonymous method and require the server to select it.
        await stream.WriteAsync(new byte[] { 5, 1, 0 }, stoppingToken);
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header.AsMemory(0, 2), stoppingToken);
        if (header[0] != 5 || header[1] != 0)
            throw new IOException("The SOCKS5 proxy refused anonymous negotiation.");

        // RFC 1928 §§4–5: CONNECT carries either a binary address or a length-prefixed host.
        byte[] address;
        byte type;
        if (definition.Address is { } ip)
        {
            address = ip.GetAddressBytes();
            type = address.Length == 4 ? (byte)1 : (byte)4;
        }
        else
        {
            string host = new IdnMapping().GetAscii(definition.TlsHostName);
            if (host.Length is 0 or > 255)
                throw new IOException("The forwarder hostname is too long for SOCKS5.");

            address = new byte[host.Length + 1];
            address[0] = (byte)host.Length;
            Encoding.ASCII.GetBytes(host, address.AsSpan(1));
            type = 3;
        }
        byte[] request = new byte[4 + address.Length + 2];
        request[0] = 5;
        request[1] = 1;
        request[3] = type;
        address.CopyTo(request, 4);
        BinaryPrimitives.WriteUInt16BigEndian(
            request.AsSpan(request.Length - 2),
            checked((ushort)definition.Port)
        );
        await stream.WriteAsync(request, stoppingToken);

        // RFC 1928 §6: consume the complete bound endpoint before reading any upstream bytes.
        await stream.ReadExactlyAsync(header, stoppingToken);
        if (header[0] != 5 || header[1] != 0 || header[2] != 0)
            throw new IOException(
                "The SOCKS5 proxy refused the connection or sent an invalid reply."
            );

        int length;
        switch (header[3])
        {
            case 1:
                length = 4;
                break;
            case 4:
                length = 16;
                break;
            case 3:
                await stream.ReadExactlyAsync(header.AsMemory(0, 1), stoppingToken);
                length = header[0];
                if (length == 0)
                    throw new IOException("The SOCKS5 proxy returned an empty bound hostname.");
                break;
            default:
                throw new IOException("The SOCKS5 proxy returned an unknown address type.");
        }
        await stream.ReadExactlyAsync(new byte[length + 2], stoppingToken);
    }
}
