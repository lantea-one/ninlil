using System.Buffers.Binary;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire.Records;

/// <summary>Carries the algorithm, validity interval and opaque data of a TKEY resource record (RFC 2930 §2).</summary>
public sealed class TkeyRecordData(
    DnsName algorithm,
    uint inception,
    uint expiration,
    TkeyModeEnum mode,
    DnsResponseCodeEnum error,
    byte[] keyData,
    byte[] otherData
) : IDnsRecordData
{
    /// <summary>The domain name identifying the algorithm that uses the key.</summary>
    public DnsName Algorithm { get; } = algorithm;

    /// <summary>The start of key validity, in seconds since the Unix epoch modulo 2^32.</summary>
    public uint Inception { get; } = inception;

    /// <summary>The end of key validity in the same units as inception.</summary>
    public uint Expiration { get; } = expiration;

    /// <summary>The purpose of the exchange, including mode values unknown to this server.</summary>
    public TkeyModeEnum Mode { get; } = mode;

    /// <summary>The extended response code carried by this record.</summary>
    public DnsResponseCodeEnum Error { get; } = error;

    /// <summary>The mode-specific key exchange data.</summary>
    public byte[] KeyData { get; } = keyData;

    /// <summary>Additional opaque data following the key exchange data.</summary>
    public byte[] OtherData { get; } = otherData;
}

/// <summary>Reads and writes TKEY RDATA for the codec registry and checks its layout for the message reader.</summary>
public sealed class TkeyRecordDataCodec : IDnsRecordDataCodec
{
    // RFC 2930 §2 places 14 fixed octets before Key Data and the two-octet Other Size after it.
    private const int KeyOffset = 14;
    private const int FixedLength = KeyOffset + sizeof(ushort);

    /// <inheritdoc />
    public DnsResourceRecordTypeEnum RecordType => DnsResourceRecordTypeEnum.TKey;

    /// <inheritdoc />
    public Type DataType => typeof(TkeyRecordData);

    /// <summary>Checks the complete record before a caller allocates any key or other data.</summary>
    internal static (int NameLength, int KeyLength) Validate(ReadOnlySpan<byte> rdata)
    {
        if (rdata.Length > ushort.MaxValue)
            throw new FormatException("TKEY RDATA exceeds the DNS record length limit.");

        // RFC 3597 §4 excludes TKEY from the types that can compress names in RDATA.
        int offset = 0;
        while (true)
        {
            if (offset >= rdata.Length || offset >= DnsName.MaximumWireLength)
                throw new FormatException("TKEY has an incomplete or oversized algorithm name.");

            int labelLength = rdata[offset++];
            if (labelLength == 0)
                break;

            if (labelLength > 63 || labelLength > rdata.Length - offset)
                throw new FormatException("TKEY has an invalid algorithm label.");

            offset += labelLength;
        }

        ReadOnlySpan<byte> fields = rdata[offset..];
        if (fields.Length < FixedLength)
            throw new FormatException("TKEY is missing required fields.");

        int keyLength = BinaryPrimitives.ReadUInt16BigEndian(
            fields[(KeyOffset - sizeof(ushort))..]
        );
        if (keyLength > fields.Length - FixedLength)
            throw new FormatException("TKEY key size exceeds the available data.");

        int otherLength = BinaryPrimitives.ReadUInt16BigEndian(fields[(KeyOffset + keyLength)..]);
        if (otherLength != fields.Length - FixedLength - keyLength)
            throw new FormatException("TKEY other size does not match the remaining data.");

        return (offset, keyLength);
    }

    /// <inheritdoc />
    public IDnsRecordData Read(ReadOnlySpan<byte> rdata)
    {
        (int nameLength, int keyLength) = Validate(rdata);
        int offset = 0;
        DnsName algorithm = DnsMessageReader.ReadName(rdata[..nameLength], ref offset);
        ReadOnlySpan<byte> fields = rdata[nameLength..];
        return new TkeyRecordData(
            algorithm,
            BinaryPrimitives.ReadUInt32BigEndian(fields),
            BinaryPrimitives.ReadUInt32BigEndian(fields[4..]),
            (TkeyModeEnum)BinaryPrimitives.ReadUInt16BigEndian(fields[8..]),
            (DnsResponseCodeEnum)BinaryPrimitives.ReadUInt16BigEndian(fields[10..]),
            fields.Slice(KeyOffset, keyLength).ToArray(),
            fields[(FixedLength + keyLength)..].ToArray()
        );
    }

    /// <inheritdoc />
    public byte[] Write(IDnsRecordData data)
    {
        TkeyRecordData typed = (TkeyRecordData)data;
        long length =
            typed.Algorithm.WireLength
            + FixedLength
            + (long)typed.KeyData.Length
            + typed.OtherData.Length;
        if (length > ushort.MaxValue)
            throw new ArgumentException(
                "TKEY RDATA exceeds the DNS record length limit.",
                nameof(data)
            );

        byte[] rdata = new byte[(int)length];
        typed.Algorithm.ToUncompressedWireBytes().CopyTo(rdata, 0);
        Span<byte> fields = rdata.AsSpan(typed.Algorithm.WireLength);
        BinaryPrimitives.WriteUInt32BigEndian(fields, typed.Inception);
        BinaryPrimitives.WriteUInt32BigEndian(fields[4..], typed.Expiration);
        BinaryPrimitives.WriteUInt16BigEndian(fields[8..], (ushort)typed.Mode);
        BinaryPrimitives.WriteUInt16BigEndian(fields[10..], (ushort)typed.Error);
        BinaryPrimitives.WriteUInt16BigEndian(fields[12..], (ushort)typed.KeyData.Length);
        typed.KeyData.CopyTo(fields[KeyOffset..]);
        BinaryPrimitives.WriteUInt16BigEndian(
            fields[(KeyOffset + typed.KeyData.Length)..],
            (ushort)typed.OtherData.Length
        );
        typed.OtherData.CopyTo(fields[(FixedLength + typed.KeyData.Length)..]);
        return rdata;
    }
}
