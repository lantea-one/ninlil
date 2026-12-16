using Ninlil.Dns.Server.Forwarding.Clients;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Tests;

/// <summary>
/// Checks upstream TCP framing with a duplex stream that records each write and
/// delivers a canned response one byte at a time.
/// </summary>
public sealed class ForwarderTcpFrameTests
{
    /// <summary>The receiver can read a complete request without acknowledging a separate length prefix.</summary>
    [Fact]
    public async Task ExchangeAsync_WithARequest_WritesItsPrefixAndPayloadTogether()
    {
        // RFC 1035 §4.2.2 counts the payload bytes in the two-octet length field.
        using RecordingStream stream = new([0, 2, 0x12, 0x34]);
        byte[] request = new byte[258];
        request[^1] = 0xff;
        byte[] reply = await ForwarderTcpFrame.ExchangeAsync(
            stream,
            request,
            CancellationToken.None
        );
        byte[] frame = Assert.Single(stream.Writes);
        Assert.Equal((byte)1, frame[0]);
        Assert.Equal((byte)2, frame[1]);
        Assert.Equal(request, frame[2..]);
        Assert.Equal(new byte[] { 0x12, 0x34 }, reply);
    }

    /// <summary>An oversized packet cannot be represented in the length field.</summary>
    [Fact]
    public async Task ExchangeAsync_WhenTheLengthExceedsTwoOctets_RejectsThePacketBeforeWriting()
    {
        using RecordingStream stream = new([0, 0]);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ForwarderTcpFrame.ExchangeAsync(
                stream,
                new byte[ushort.MaxValue + 1],
                CancellationToken.None
            )
        );
        Assert.Empty(stream.Writes);
    }

    /// <summary>Records outgoing frames separately from the fixture's fragmented reply.</summary>
    private sealed class RecordingStream(byte[] reply) : MemoryStream(reply)
    {
        /// <summary>Contains the bytes of each application write, in order.</summary>
        public List<byte[]> Writes { get; } = [];

        /// <inheritdoc />
        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken stoppingToken = default
        )
        {
            Writes.Add(buffer.ToArray());
            return ValueTask.CompletedTask;
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken stoppingToken = default
        ) => base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], stoppingToken);
    }
}
