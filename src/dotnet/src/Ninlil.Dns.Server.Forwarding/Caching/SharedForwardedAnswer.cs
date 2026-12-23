using System.Buffers.Binary;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Recursive.Caching;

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

    // Version 2 also carries the publisher's floor. An SOA's MINIMUM field
    // cannot be rewritten when the operator extends the negative lifetime.
    internal const int MaximumLength = HeaderLength + sizeof(uint) + ushort.MaxValue;

    internal static byte[] Encode(
        DnsMessage response,
        bool isSecure,
        DateTimeOffset stored,
        DateTimeOffset expires,
        uint minimum = 0
    )
    {
        byte[] wire = DnsMessageWriter.Write(response);
        if (wire.Length > ushort.MaxValue)
            return null;

        int offset = minimum == 0 ? HeaderLength : HeaderLength + sizeof(uint);
        byte[] value = new byte[offset + wire.Length];
        value[0] = minimum == 0 ? (byte)1 : (byte)2;
        if (minimum != 0)
            BinaryPrimitives.WriteUInt32BigEndian(value.AsSpan(HeaderLength), minimum);
        value[1] = isSecure ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt64BigEndian(value.AsSpan(2), stored.UtcTicks);
        BinaryPrimitives.WriteInt64BigEndian(value.AsSpan(10), expires.UtcTicks);
        wire.CopyTo(value, offset);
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
            || value[0] is not (1 or 2)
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
        int offset = value[0] == 1 ? HeaderLength : HeaderLength + sizeof(uint);
        if (value.Length - offset is <= 0 or > ushort.MaxValue)
            return null;
        uint minimum =
            value[0] == 1 ? 0 : BinaryPrimitives.ReadUInt32BigEndian(value.AsSpan(HeaderLength));
        if (minimum > CacheLifetimeBounds.Limit.TotalSeconds)
            return null;
        CacheLifetimeBounds bounds = new(TimeSpan.FromSeconds(minimum), TimeSpan.Zero);
        DnsMessage response = DnsMessageReader.Read(value.AsSpan(offset));
        DnsQuestion question = new(key.Name, key.Type, key.Class);
        if (
            (minimum > 0 && (value[1] == 1 || ForwardedResponseCache.HasSignatures(response)))
            || !response.IsResponse
            || response.Opcode != DnsOpcodeEnum.Query
            || response.Questions.Count != 1
            || response.Questions[0] != question
            || ForwardedResponseCache.ComputeBoundedLifetime(question, response, stored, bounds)
                is not { } lifetime
            || expiryTicks - storedTicks > lifetime.Ticks
        )
            return null;
        return new ForwardedResponseCacheEntry(
            response,
            stored,
            new DateTimeOffset(expiryTicks, TimeSpan.Zero),
            value[1] == 1,
            bounds
        );
    }
}
