using System.Buffers.Binary;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests.Wire.Records;

/// <summary>Exercises the TKEY codec and message reader with hand-built DNS wire data.</summary>
public class TkeyRecordCodecTests
{
    // RFC 2930 §2. The owner and algorithm are the same name so the writer has a compression opportunity.
    private const string MessageHeaderAndRecord =
        "123480000000000100000000086773732D747369670000F900FF00000000";
    private const string Algorithm = "086773732D7473696700";
    private const string Times = "81234567FEDCBA98";

    /// <summary>Checks every field against the wire and both writers against the original message.</summary>
    [Theory]
    [InlineData("00030011000300FF800002EF01", TkeyModeEnum.GssApiNegotiation, 17, "00FF80", "EF01")]
    [InlineData("0005000000000000", TkeyModeEnum.KeyDeletion, 0, "", "")]
    [InlineData("FA01FFEE00000000", (TkeyModeEnum)0xFA01, 0xFFEE, "", "")]
    public void Read_CompleteRecord_RoundTripsAllFields(
        string tail,
        TkeyModeEnum mode,
        ushort error,
        string keyHex,
        string otherHex
    )
    {
        byte[] packet = BuildMessage(Algorithm + Times + tail);
        DnsMessage message = DnsMessageReader.Read(packet);
        DnsResourceRecord record = Assert.Single(message.Answers);
        IDnsRecordData data = DnsRecordDataCodecRegistry.Decode(record.Type, record.Data);
        TkeyRecordData typed = Assert.IsType<TkeyRecordData>(data);
        Assert.Equal(DnsName.Parse("gss-tsig."), typed.Algorithm);
        Assert.Equal(0x81234567u, typed.Inception);
        Assert.Equal(0xFEDCBA98u, typed.Expiration);
        Assert.Equal(mode, typed.Mode);
        Assert.Equal(error, (ushort)typed.Error);
        Assert.Equal(Convert.FromHexString(keyHex), typed.KeyData);
        Assert.Equal(Convert.FromHexString(otherHex), typed.OtherData);
        Assert.Equal(record.Data, DnsRecordDataCodecRegistry.Encode(record.Type, data));
        Assert.Equal(packet, DnsMessageWriter.Write(message));
    }

    /// <summary>Checks inner length fields independently of the enclosing record length.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("0867")]
    [InlineData("C00C" + Times + "0005000000000000")]
    [InlineData(Algorithm + Times + "00050000")]
    [InlineData(Algorithm + Times + "000300000003CA")]
    [InlineData(Algorithm + Times + "000300000001CA00")]
    [InlineData(Algorithm + Times + "0003000000000001")]
    [InlineData(Algorithm + Times + "0005000000000000FF")]
    public void Read_MalformedTkey_ReportsMessageFormatError(string rdataHex)
    {
        Assert.Throws<FormatException>(() => DnsMessageReader.Read(BuildMessage(rdataHex)));
    }

    /// <summary>Exercises the full 16-bit RDLENGTH and both embedded size fields.</summary>
    [Theory]
    [InlineData(65518, 0, true)]
    [InlineData(0, 65518, true)]
    [InlineData(32760, 32759, false)]
    [InlineData(65536, 0, false)]
    [InlineData(0, 65536, false)]
    public void Write_LargeData_EnforcesRecordLength(int keyLength, int otherLength, bool fits)
    {
        Assert.True(
            DnsRecordDataCodecRegistry.TryGetCodec(
                DnsResourceRecordTypeEnum.TKey,
                out IDnsRecordDataCodec codec
            )
        );
        TkeyRecordData data = new(
            DnsName.Root,
            0,
            0,
            TkeyModeEnum.GssApiNegotiation,
            DnsResponseCodeEnum.NoError,
            new byte[keyLength],
            new byte[otherLength]
        );
        if (!fits)
        {
            Assert.Throws<ArgumentException>(() => codec.Write(data));
            return;
        }

        byte[] wire = codec.Write(data);
        Assert.Equal(ushort.MaxValue, wire.Length);
        TkeyRecordData decoded = Assert.IsType<TkeyRecordData>(codec.Read(wire));
        Assert.Equal(keyLength, decoded.KeyData.Length);
        Assert.Equal(otherLength, decoded.OtherData.Length);
    }

    private static byte[] BuildMessage(string rdataHex)
    {
        byte[] prefix = Convert.FromHexString(MessageHeaderAndRecord);
        byte[] rdata = Convert.FromHexString(rdataHex);
        byte[] packet = [.. prefix, 0, 0, .. rdata];
        BinaryPrimitives.WriteUInt16BigEndian(
            packet.AsSpan(prefix.Length),
            checked((ushort)rdata.Length)
        );
        return packet;
    }
}
