using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.MasterFile;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests;

/// <summary>Checks the presentation of opaque key data, fingerprints and DNSSEC metadata through the public registry.</summary>
public sealed class SecurityPresentationTests
{
    /// <summary>The formatted text reproduces the original RDATA octets for every security record codec.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.DS, "123 8 2 0102")]
    [InlineData(DnsResourceRecordTypeEnum.Cds, "0 0 0 00")]
    [InlineData(DnsResourceRecordTypeEnum.DnsKey, "385 3 13 AQID BA==")]
    [InlineData(DnsResourceRecordTypeEnum.CdnsKey, "0 3 0 AA==")]
    [InlineData(DnsResourceRecordTypeEnum.Tlsa, "3 1 1 0102")]
    [InlineData(DnsResourceRecordTypeEnum.SmimeA, "2 0 1 0102")]
    [InlineData(DnsResourceRecordTypeEnum.SshFp, "4 2 FF EE")]
    [InlineData(DnsResourceRecordTypeEnum.Cert, "PKIX 123 RSASHA256 AQID")]
    [InlineData(DnsResourceRecordTypeEnum.OpenPgpKey, "AQID BA==")]
    [InlineData(DnsResourceRecordTypeEnum.IpSecKey, "10 3 2 gw AQID")]
    [InlineData(DnsResourceRecordTypeEnum.IpSecKey, "10 0 0 .")]
    [InlineData(
        DnsResourceRecordTypeEnum.RrSig,
        "AAAA 8 2 3600 20270101000000 1700000000 123 @ AQID"
    )]
    [InlineData(DnsResourceRecordTypeEnum.Nsec, "next A AAAA TYPE65400")]
    [InlineData(DnsResourceRecordTypeEnum.Nsec3, "1 1 2 aabb 0410 A AAAA")]
    [InlineData(DnsResourceRecordTypeEnum.Nsec3Param, "1 0 2 -")]
    public void Format_AfterParsing_RecordHasTheSameWireData(
        DnsResourceRecordTypeEnum type,
        string text
    )
    {
        DnsName origin = DnsName.Parse("example.");
        Assert.True(DnsRecordDataCodecRegistry.TryGetPresentationCodec(type, out var codec));
        var data = codec.Parse(MasterFileText.Tokenize(text), origin);
        string formatted = codec.Format(data, origin);
        var parsed = codec.Parse(MasterFileText.Tokenize(formatted), origin);
        Assert.Equal(
            DnsRecordDataCodecRegistry.Encode(type, data),
            DnsRecordDataCodecRegistry.Encode(type, parsed)
        );
    }

    /// <summary>Fixed binary fixtures verify the registry's field order and binary alphabets.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.DS, "258 8 2 A1B2", "01020802A1B2")]
    [InlineData(DnsResourceRecordTypeEnum.DnsKey, "257 3 13 AQID", "0101030D010203")]
    [InlineData(DnsResourceRecordTypeEnum.Nsec3Param, "1 0 258 AB12", "0100010202AB12")]
    [InlineData(DnsResourceRecordTypeEnum.Nsec3, "1 1 0 - 0410", "0101000000020102")]
    public void Parse_WithBinaryFields_ProducesExpectedOctets(
        DnsResourceRecordTypeEnum type,
        string text,
        string hex
    )
    {
        Assert.True(DnsRecordDataCodecRegistry.TryGetPresentationCodec(type, out var codec));
        var data = codec.Parse(MasterFileText.Tokenize(text), DnsName.Root);
        Assert.Equal(Convert.FromHexString(hex), DnsRecordDataCodecRegistry.Encode(type, data));
    }

    /// <summary>Malformed octets, names, field counts and dates are reported as presentation errors.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.Nsec3, "1 0 0 - 0411 A")]
    [InlineData(DnsResourceRecordTypeEnum.Nsec3Param, "1 0 0 - extra")]
    [InlineData(DnsResourceRecordTypeEnum.DnsKey, "257 4 13 AQID")]
    [InlineData(DnsResourceRecordTypeEnum.SshFp, "3 1 ABC")]
    [InlineData(DnsResourceRecordTypeEnum.IpSecKey, "0 1 0 ::1")]
    [InlineData(DnsResourceRecordTypeEnum.RrSig, "A 8 2 3600 20261301000000 0 12 @ AQID")]
    public void Parse_WithInvalidFields_ThrowsFormatException(
        DnsResourceRecordTypeEnum type,
        string text
    )
    {
        Assert.True(DnsRecordDataCodecRegistry.TryGetPresentationCodec(type, out var codec));
        Assert.Throws<FormatException>(() =>
            codec.Parse(MasterFileText.Tokenize(text), DnsName.Root)
        );
    }
}
