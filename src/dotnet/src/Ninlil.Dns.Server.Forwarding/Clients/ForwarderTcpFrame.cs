using System.Buffers;
using System.Buffers.Binary;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Clients;

/// <summary>
///     Exchanges one length-prefixed packet with a plain TCP, TLS or DNSCrypt upstream.
/// </summary>
internal static class ForwarderTcpFrame
{
    /// <summary>Sends the request in one write and reads one complete response from the stream.</summary>
    /// <exception cref="InvalidDataException">The request exceeds the two-octet frame length.</exception>
    public static async Task<byte[]> ExchangeAsync(
        Stream stream,
        byte[] packet,
        CancellationToken stoppingToken
    )
    {
        if (packet.Length > ushort.MaxValue)
            throw new InvalidDataException(
                "The upstream TCP request exceeds the 65,535-byte frame limit."
            );

        // RFC 7766 §8 recommends writing the prefix and message together. With a separate
        // prefix, Nagle's algorithm can hold a small payload until the peer acknowledges it.
        int length = sizeof(ushort) + packet.Length;
        byte[] frame = ArrayPool<byte>.Shared.Rent(length);
        ushort responseLength;
        try
        {
            BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)packet.Length);
            packet.CopyTo(frame, sizeof(ushort));
            await stream.WriteAsync(frame.AsMemory(0, length), stoppingToken);
            await stream.ReadExactlyAsync(frame.AsMemory(0, sizeof(ushort)), stoppingToken);
            responseLength = BinaryPrimitives.ReadUInt16BigEndian(frame);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }

        byte[] response = new byte[responseLength];
        await stream.ReadExactlyAsync(response, stoppingToken);
        return response;
    }
}
