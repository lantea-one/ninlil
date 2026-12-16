using System.Buffers.Binary;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Caching;

/// <summary>
///     Encodes a DNS answer with the original observation and expiration times. A peer
///     checks the decoded question, cacheability and signature lifetime before admitting it.
/// </summary>
internal static class SharedForwardedAnswer
{
    // Version and validation flag occupy one byte each, followed by the two UTC tick counts.
    private const int HeaderLength = 18;
    internal const int MaximumLength = HeaderLength + ushort.MaxValue;

    internal static byte[] Encode(
        DnsMessage response,
        bool isSecure,
        DateTimeOffset stored,
        DateTimeOffset expires
    )
    {
        byte[] wire = DnsMessageWriter.Write(response);
        if (wire.Length > ushort.MaxValue)
            return null;

        byte[] value = new byte[HeaderLength + wire.Length];
        value[0] = 1;
        value[1] = isSecure ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64BigEndian(value.AsSpan(2), stored.UtcTicks);
        BinaryPrimitives.WriteInt64BigEndian(value.AsSpan(10), expires.UtcTicks);
        wire.CopyTo(value, HeaderLength);
        return value;
    }

    internal static ForwardedResponseCacheEntry Decode(
        byte[] value,
        ForwardedResponseCacheKey key,
        DateTimeOffset now
    )
    {
        if (
            value is null
            || value.Length is <= HeaderLength or > MaximumLength
            || value[0] != 1
            || value[1] > 1
            || value[1] == 1 && !key.Validated
        )
            return null;

        // RFC 2308 §5 ages negative answers just like positive ones. Importing a peer's
        // entry must preserve the original observation time, including across further hops.
        long storedTicks = BinaryPrimitives.ReadInt64BigEndian(value.AsSpan(2));
        long expiryTicks = BinaryPrimitives.ReadInt64BigEndian(value.AsSpan(10));
        if (
            storedTicks <= 0
            || storedTicks > now.UtcTicks
            || expiryTicks <= now.UtcTicks
            || expiryTicks > DateTimeOffset.MaxValue.UtcTicks
        )
            return null;

        DateTimeOffset stored = new(storedTicks, TimeSpan.Zero);
        DnsMessage response = DnsMessageReader.Read(value.AsSpan(HeaderLength));
        DnsQuestion question = new(key.Name, key.Type, key.Class);
        if (
            !response.IsResponse
            || response.Opcode != DnsOpcodeEnum.Query
            || response.Questions.Count != 1
            || response.Questions[0] != question
            || ForwardedResponseCache.ComputeLifetime(question, response, stored)
                is not { } lifetime
            || expiryTicks - storedTicks > lifetime.Ticks
        )
            return null;
        return new ForwardedResponseCacheEntry(
            response,
            stored,
            new DateTimeOffset(expiryTicks, TimeSpan.Zero),
            value[1] == 1
        );
    }
}
