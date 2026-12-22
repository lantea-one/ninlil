using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests.Wire.Records;

/// <summary>
///     This class tests the DNSSEC record codecs (DS/CDS, DNSKEY/CDNSKEY, RRSIG, NSEC, NSEC3 and
///     NSEC3PARAM) by round-tripping records and checking specific wire bytes.
/// </summary>
public class DnssecRecordCodecTests
{
    /// <summary>
    ///     Preserves the DS key tag, algorithm, digest type and digest across the wire round trip.
    /// </summary>
    [Fact]
    public void DsRoundTripsThroughItsOwnCodec()
    {
        DsRecordData ds = new(12345, DnssecAlgorithmEnum.EcdsaP256Sha256, 2, [1, 2, 3, 4, 5]);

        byte[] wire = DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.DS, ds);
        DsRecordData decoded = (DsRecordData)
            DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.DS, wire);

        Assert.Equal(ds, decoded);
    }

    /// <summary>
    ///     Uses the same RDATA and model for DS and CDS while the registry keeps distinct record
    ///     types.
    /// </summary>
    [Fact]
    public void CdsSharesDsExactWireShapeAsDistinctRecordType()
    {
        DsRecordData ds = new(12345, DnssecAlgorithmEnum.EcdsaP256Sha256, 2, [1, 2, 3, 4, 5]);

        byte[] dsWire = DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.DS, ds);
        byte[] cdsWire = DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.Cds, ds);

        Assert.Equal(dsWire, cdsWire);

        DnsRecordDataCodecRegistry.TryGetCodec(
            DnsResourceRecordTypeEnum.DS,
            out IDnsRecordDataCodec dsCodec
        );
        DnsRecordDataCodecRegistry.TryGetCodec(
            DnsResourceRecordTypeEnum.Cds,
            out IDnsRecordDataCodec cdsCodec
        );

        Assert.NotEqual(dsCodec.RecordType, cdsCodec.RecordType);
        Assert.Equal(dsCodec.DataType, cdsCodec.DataType);
    }

    /// <summary>
    ///     Preserves key flags and checks the protocol octet required by RFC 4034 §2.1.2.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void DnsKeyRoundTripsWithFlagsPreserved(bool isZoneKey, bool isSecureEntryPoint)
    {
        DnsKeyRecordData key = new(
            isZoneKey,
            isSecureEntryPoint,
            DnssecAlgorithmEnum.Ed25519,
            [.. Enumerable.Range(0, 32).Select(i => (byte)i)]
        );

        byte[] wire = DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.DnsKey, key);

        Assert.Equal(3, wire[2]); // Protocol is always 3, per RFC 4034 §2.1.2.

        DnsKeyRecordData decoded = (DnsKeyRecordData)
            DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.DnsKey, wire);

        Assert.Equal(key, decoded);
    }

    /// <summary>
    ///     Produces identical RDATA for DNSKEY and CDNSKEY when they carry the same key fields.
    /// </summary>
    [Fact]
    public void CdnsKeySharesDnsKeyExactWireShape()
    {
        DnsKeyRecordData key = new(true, true, DnssecAlgorithmEnum.RsaSha256, [0xAA, 0xBB]);

        byte[] dnsKeyWire = DnsRecordDataCodecRegistry.Encode(
            DnsResourceRecordTypeEnum.DnsKey,
            key
        );
        byte[] cdnsKeyWire = DnsRecordDataCodecRegistry.Encode(
            DnsResourceRecordTypeEnum.CdnsKey,
            key
        );

        Assert.Equal(dnsKeyWire, cdnsKeyWire);
    }

    /// <summary>
    ///     Recovers signature fields and checks that the signer name starts with an uncompressed
    ///     label.
    /// </summary>
    [Fact]
    public void RrSigRoundTripsAndSignerNameIsUncompressed()
    {
        RrSigRecordData rrsig = new(
            DnsResourceRecordTypeEnum.A,
            DnssecAlgorithmEnum.EcdsaP256Sha256,
            2,
            3600,
            1893456000,
            1861920000,
            54321,
            DnsName.Parse("example.com"),
            [.. Enumerable.Range(0, 64).Select(i => (byte)(i * 3))]
        );

        byte[] wire = DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.RrSig, rrsig);
        RrSigRecordData decoded = (RrSigRecordData)
            DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.RrSig, wire);

        Assert.Equal(rrsig, decoded);

        // Byte 18 onward is the Signer's Name, which RFC 4034 §3.1.7 forbids compressing, so
        // the top two bits of its first byte must not be set.
        Assert.True((wire[18] & 0xC0) == 0 || wire[18] == 0);
    }

    /// <summary>
    ///     Preserves the NSEC successor name and the resource record types across two bitmap
    ///     windows.
    /// </summary>
    [Fact]
    public void NsecRoundTripsAcrossTwoBitmapWindows()
    {
        DnsName nextName = DnsName.Parse("next.example.com");
        List<DnsResourceRecordTypeEnum> types =
        [
            DnsResourceRecordTypeEnum.A,
            DnsResourceRecordTypeEnum.NS,
            DnsResourceRecordTypeEnum.RrSig,
            DnsResourceRecordTypeEnum.Nsec,
            DnsResourceRecordTypeEnum.Caa, // 257, which forces a second bitmap window.
        ];

        NsecRecordData nsec = new(nextName, types);
        byte[] wire = DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.Nsec, nsec);
        NsecRecordData decoded = (NsecRecordData)
            DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Nsec, wire);

        Assert.Equal(nextName, decoded.NextDomainName);
        Assert.Equal(types.OrderBy(t => (int)t), decoded.Types.OrderBy(t => (int)t));
    }

    /// <summary>Compares the encoded type window directly with its expected bytes.</summary>
    [Fact]
    public void NsecBitmapMatchesHandVerifiedBytesForASimpleTypeSet()
    {
        // {A=1, NS=2}: window 0, bitmap length 1, byte 0x60
        // (bit index 1 -> 0x80>>1=0x40, bit index 2 -> 0x80>>2=0x20, combined 0x60).
        NsecRecordData nsec = new(
            DnsName.Root,
            [DnsResourceRecordTypeEnum.A, DnsResourceRecordTypeEnum.NS]
        );
        byte[] wire = DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.Nsec, nsec);

        // Skip the Next Domain Name (root = 1 byte, the trailing zero label).
        byte[] bitmap = wire[1..];

        Assert.Equal(new byte[] { 0x00, 0x01, 0x60 }, bitmap);
    }

    /// <summary>
    ///     Keeps salt, type entries and the Opt-Out bit through encoding and decoding.
    /// </summary>
    [Fact]
    public void Nsec3RoundTripsWithOptOutSaltAndTypes()
    {
        Nsec3RecordData nsec3 = new(
            1,
            true,
            10,
            [0xDE, 0xAD, 0xBE, 0xEF],
            [.. Enumerable.Range(0, 20).Select(i => (byte)i)],
            [DnsResourceRecordTypeEnum.A, DnsResourceRecordTypeEnum.RrSig]
        );

        byte[] wire = DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.Nsec3, nsec3);

        Assert.Equal(0x01, wire[1] & 0x01); // Opt-Out is the least significant Flags bit.

        Nsec3RecordData decoded = (Nsec3RecordData)
            DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Nsec3, wire);

        Assert.Equal(nsec3, decoded);
    }

    /// <summary>Handles empty salt and type fields with Opt-Out disabled.</summary>
    [Fact]
    public void Nsec3WithNoSaltNoOptOutAndNoTypesStillRoundTrips()
    {
        Nsec3RecordData nsec3 = new(1, false, 0, [], [1, 2, 3], []);

        byte[] wire = DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.Nsec3, nsec3);
        Nsec3RecordData decoded = (Nsec3RecordData)
            DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Nsec3, wire);

        Assert.Equal(nsec3, decoded);
    }

    // RFC 5155 §3.1.2: the Flags octet sits at offset 1. Only bit 0 (Opt-Out) is defined, but the
    // other bits survive a round trip so a validator can ignore the record (RFC 5155 §8.2).
    /// <summary>
    ///     Preserves the full flags byte and derives Opt-Out and validity from its bits.
    /// </summary>
    /// <param name="flags">The entire flags byte read from RDATA.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(0xFF)]
    public void Nsec3RoundTripsTheWholeFlagsOctet(byte flags)
    {
        byte[] wire =
        [
            1, // Hash Algorithm
            flags,
            0x00,
            0x05, // Iterations
            0, // Salt Length
            2,
            0xAA,
            0xBB, // Hash Length, Next Hashed Owner Name
            0x00,
            0x01,
            0x40, // Type Bit Maps: window 0, 1 octet, A
        ];

        Nsec3RecordData decoded = (Nsec3RecordData)
            DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Nsec3, wire);

        Assert.Equal(flags, decoded.Flags);
        Assert.Equal((flags & 1) != 0, decoded.IsOptOut);
        Assert.Equal(flags <= 1, decoded.HasValidFlags);
        Assert.Equal(
            wire,
            DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.Nsec3, decoded)
        );
    }

    // RFC 5155 §4.1.2: NSEC3PARAM with a nonzero Flags value must be ignored, so the value has to
    // survive decoding.
    /// <summary>
    ///     Preserves the full parameter flags byte and marks nonzero values invalid.
    /// </summary>
    /// <param name="flags">The parameter flags byte read from RDATA.</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(0x80)]
    public void Nsec3ParamRoundTripsTheWholeFlagsOctet(byte flags)
    {
        byte[] wire = [1, flags, 0x00, 0x0A, 1, 0xCD]; // Hash Algorithm, Flags, Iterations, Salt

        Nsec3ParamRecordData decoded = (Nsec3ParamRecordData)
            DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Nsec3Param, wire);

        Assert.Equal(flags, decoded.Flags);
        Assert.Equal(flags == 0, decoded.HasValidFlags);
        Assert.Equal(
            wire,
            DnsRecordDataCodecRegistry.Encode(DnsResourceRecordTypeEnum.Nsec3Param, decoded)
        );
    }

    /// <summary>
    ///     Keeps the full flags value in JSON and accepts the Boolean-only Opt-Out form.
    /// </summary>
    [Fact]
    public void Nsec3Json_RoundTripsFlagsAndStillReadsIsOptOutAlone()
    {
        Nsec3RecordData withFlags = new(1, false, 0, [], [1, 2], []) { Flags = 3 };

        string json = Ninlil.Common.Serializer.JsonSerializer.Serialize(withFlags);
        Nsec3RecordData back = Ninlil.Common.Serializer.JsonSerializer.Deserialize<Nsec3RecordData>(
            json
        );
        Assert.Equal(withFlags, back);

        // Stored rows and API clients that only know isOptOut keep working.
        Nsec3RecordData optOutOnly =
            Ninlil.Common.Serializer.JsonSerializer.Deserialize<Nsec3RecordData>(
                "{\"hashAlgorithm\":1,\"isOptOut\":true,\"iterations\":0,\"salt\":\"\",\"nextHashedOwnerName\":\"AQI=\",\"types\":[]}"
            );
        Assert.Equal(1, optOutOnly.Flags);
    }

    /// <summary>
    ///     Checks the fixed header and salt width as well as the parameter values after decoding.
    /// </summary>
    [Fact]
    public void Nsec3ParamRoundTrips()
    {
        Nsec3ParamRecordData param = new(1, 15, [0x01, 0x02, 0x03]);

        byte[] wire = DnsRecordDataCodecRegistry.Encode(
            DnsResourceRecordTypeEnum.Nsec3Param,
            param
        );

        Assert.Equal(5 + 3, wire.Length);

        Nsec3ParamRecordData decoded = (Nsec3ParamRecordData)
            DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Nsec3Param, wire);

        Assert.Equal(param, decoded);
    }
}
