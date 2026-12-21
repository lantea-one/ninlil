using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.MasterFile;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests;

/// <summary>Checks typed presentation fields and their equivalent wire representation.</summary>
public sealed class CommonPresentationTests
{
    /// <summary>A relative MX exchange resolves against the current master-file origin.</summary>
    [Fact]
    public void Parse_ForAnMxLine_ProducesPreferenceAndExchange()
    {
        Assert.True(
            DnsRecordDataCodecRegistry.TryGetPresentationCodec(
                DnsResourceRecordTypeEnum.MX,
                out var codec
            )
        );
        var data = Assert.IsType<MxRecordData>(
            codec.Parse(["10", "mail"], DnsName.Parse("example."))
        );
        Assert.Equal((ushort)10, data.Preference);
        Assert.Equal(DnsName.Parse("mail.example."), data.Exchange);
    }

    /// <summary>Each textual record produces the same wire bytes after export and reimport.</summary>
    [Theory]
    [InlineData("A", "192.0.2.5")]
    [InlineData("AAAA", "2001:db8::5")]
    [InlineData("NS", "ns")]
    [InlineData("CNAME", "real")]
    [InlineData("DNAME", "branch")]
    [InlineData("PTR", "real")]
    [InlineData("MX", "10 mail")]
    [InlineData("TXT", "\"first string\" \"second\\059string\"")]
    [InlineData("HINFO", "\"cpu\" \"some OS\"")]
    [InlineData("SOA", "ns hostmaster 2026010101 900 500 4500 30")]
    [InlineData("SRV", "2 3 80 www")]
    [InlineData("CAA", "128 issue \"ca.example; account=7\"")]
    [InlineData("RP", "hostmaster contact")]
    [InlineData("KX", "2 exchanger")]
    [InlineData("AFSDB", "1 afs")]
    [InlineData("APL", "!1:192.0.2.0/24 2:2001:db8::/32")]
    [InlineData("EUI48", "00-11-22-33-44-ab")]
    [InlineData("EUI64", "00-11-22-33-44-ab-cd-ef")]
    [InlineData("NAPTR", "10 20 \"U\" \"E2U+sip\" \"!^.*$!sip:one@example.!\" .")]
    [InlineData("URI", "2 3 \"https://example.test/path\"")]
    public void Format_AfterParsing_PreservesWireRdata(string typeName, string source)
    {
        var type = System.Enum.Parse<DnsResourceRecordTypeEnum>(typeName, true);
        var origin = DnsName.Parse("example.test.");
        Assert.True(DnsRecordDataCodecRegistry.TryGetPresentationCodec(type, out var codec));
        var data = codec.Parse(MasterFileText.Tokenize(source), origin);
        string output = codec.Format(data, origin);
        var restored = codec.Parse(MasterFileText.Tokenize(output), origin);
        Assert.Equal(
            DnsRecordDataCodecRegistry.Encode(type, data),
            DnsRecordDataCodecRegistry.Encode(type, restored)
        );
    }

    /// <summary>Malformed counts, octet sequences and numeric values fail before the record reaches storage.</summary>
    [Theory]
    [InlineData("MX", "-1 mail")]
    [InlineData("MX", "65536 mail")]
    [InlineData("AAAA", "192.0.2.1")]
    [InlineData("AAAA", "fe80::1%eth0")]
    [InlineData("A", "123")]
    [InlineData("SRV", "1 2 host")]
    [InlineData("CAA", "0 bad-tag bad")]
    [InlineData("EUI64", "0-1-2-3-4-5-6-7")]
    [InlineData("APL", "1:192.0.2.0/33")]
    public void Parse_InvalidFields_ReportsFormatError(string typeName, string source)
    {
        var type = System.Enum.Parse<DnsResourceRecordTypeEnum>(typeName, true);
        Assert.True(DnsRecordDataCodecRegistry.TryGetPresentationCodec(type, out var codec));
        Assert.Throws<FormatException>(() =>
            codec.Parse(MasterFileText.Tokenize(source), DnsName.Root)
        );
    }
}
