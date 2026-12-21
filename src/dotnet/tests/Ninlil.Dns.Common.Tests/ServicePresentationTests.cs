using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.MasterFile;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests;

/// <summary>Checks the zone presentation codecs against the registered SVCB, HTTPS and LOC wire representations.</summary>
public sealed class ServicePresentationTests
{
    private static readonly DnsName Origin = DnsName.Parse("example.");

    /// <summary>Every supported form produces identical wire bytes after export and reimport.</summary>
    [Theory]
    [InlineData(
        DnsResourceRecordTypeEnum.Svcb,
        "1 target port=8443 mandatory=port,alpn alpn=\"h2,h3\" key65400=\"\\000\\255\" ipv4hint=192.0.2.1,192.0.2.2"
    )]
    [InlineData(
        DnsResourceRecordTypeEnum.Https,
        "1 . ech=AQID ipv6hint=2001:db8::1 no-default-alpn alpn=\"a\\\\,b,h2\""
    )]
    [InlineData(DnsResourceRecordTypeEnum.Https, "0 target")]
    [InlineData(DnsResourceRecordTypeEnum.Loc, "37 47 1.5 N 122 23 5.123 W -12.5m 1m 10000m 10m")]
    [InlineData(DnsResourceRecordTypeEnum.Loc, "90 S 180 E 100")]
    public void Format_AfterParsing_PreservesWireData(DnsResourceRecordTypeEnum type, string input)
    {
        Assert.True(DnsRecordDataCodecRegistry.TryGetPresentationCodec(type, out var codec));
        var parsed = codec.Parse(MasterFileText.Tokenize(input), Origin);
        var reparsed = codec.Parse(MasterFileText.Tokenize(codec.Format(parsed, Origin)), Origin);
        Assert.Equal(
            DnsRecordDataCodecRegistry.Encode(type, parsed),
            DnsRecordDataCodecRegistry.Encode(type, reparsed)
        );
    }

    /// <summary>Numeric key notation provides the port's two wire bytes. Mixed syntax must preserve the value.</summary>
    [Fact]
    public void Parse_ForNumericPortAndEscapedAlpn_ProducesExpectedWireValues()
    {
        Assert.True(
            DnsRecordDataCodecRegistry.TryGetPresentationCodec(
                DnsResourceRecordTypeEnum.Https,
                out var codec
            )
        );
        var data = Assert.IsType<ServiceBindingRecordData>(
            codec.Parse(["1", ".", @"key3=\001\187", @"alpn=a\\,b"], Origin)
        );
        Assert.Equal(new byte[] { 3, 97, 44, 98 }, data.Parameters[0].Value);
        Assert.Equal(new byte[] { 1, 187 }, data.Parameters[1].Value);
    }

    /// <summary>Invalid list members, duplicate parameters and impossible coordinates fail before storage.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.Https, "1 . port=53 key3=xx")]
    [InlineData(DnsResourceRecordTypeEnum.Https, @"1 . port=\0533")]
    [InlineData(DnsResourceRecordTypeEnum.Svcb, "1 . mandatory=port")]
    [InlineData(DnsResourceRecordTypeEnum.Https, "1 . alpn=h2,,h3")]
    [InlineData(DnsResourceRecordTypeEnum.Https, "1 . ipv6hint=192.0.2.1")]
    [InlineData(DnsResourceRecordTypeEnum.Loc, "90 1 N 0 E 0")]
    [InlineData(DnsResourceRecordTypeEnum.Loc, "0 N 0 W -100001m")]
    public void Parse_ForInvalidFields_RejectsRecord(DnsResourceRecordTypeEnum type, string input)
    {
        Assert.True(DnsRecordDataCodecRegistry.TryGetPresentationCodec(type, out var codec));
        Assert.Throws<FormatException>(() => codec.Parse(MasterFileText.Tokenize(input), Origin));
    }
}
