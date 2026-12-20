using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests.Wire;

/// <summary>Checks RFC 8914 option bytes and round trips through the DNS message codec.</summary>
public sealed class ExtendedDnsErrorTests
{
    /// <summary>The two-byte info code precedes the UTF-8 bytes, without a text length field.</summary>
    [Fact]
    public void Encode_BlockedWithText_RoundTripsTheExactOption()
    {
        ExtendedDnsError error = new(ExtendedDnsErrorCodeEnum.Blocked, "x");
        DnsEdnsOption option = error.Encode();
        Assert.Equal(15, option.Code);
        Assert.Equal(new byte[] { 0, 15, 0x78 }, option.Data);
        Assert.Equal(error, ExtendedDnsError.Decode(option.Data));
    }

    /// <summary>Both octets of the info code are mandatory even without extra text.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Decode_TruncatedInfoCode_ThrowsFormatException(int length) =>
        Assert.Throws<FormatException>(() => ExtendedDnsError.Decode(new byte[length]));

    /// <summary>Unknown codes and non-ASCII text survive a message round trip alongside other options.</summary>
    [Fact]
    public void WithExtendedError_ExistingOptions_PreservesOrderAndDoesNotMutateSource()
    {
        DnsEdnsOption other = new(65000, [1, 2]);
        DnsEdnsOptions original = new(0, 1232, true, [other]);
        DnsMessage message = new()
        {
            IsResponse = true,
            Edns = original
                .WithExtendedError(ExtendedDnsErrorCodeEnum.Blocked)
                .WithExtendedError((ExtendedDnsErrorCodeEnum)0xc123, "måne"),
        };
        byte[] wire = DnsMessageWriter.Write(message);
        DnsEdnsOptions decoded = DnsMessageReader.Read(wire).Edns;
        Assert.Single(original.Options);
        Assert.True(decoded.DnssecOk);
        Assert.Equal(1232, decoded.RequestorPayloadSize);
        Assert.Equal(3, decoded.Options.Count);
        Assert.Equal(other, decoded.Options[0]);
        Assert.Equal(new byte[] { 0, 15 }, decoded.Options[1].Data);
        Assert.Equal(
            new byte[] { 0xc1, 0x23, 0x6d, 0xc3, 0xa5, 0x6e, 0x65 },
            decoded.Options[2].Data
        );
        Assert.Equal(
            new ExtendedDnsError((ExtendedDnsErrorCodeEnum)0xc123, "måne"),
            ExtendedDnsError.Decode(decoded.Options[2].Data)
        );
    }

    /// <summary>An invalid continuation byte cannot represent UTF-8 extra text.</summary>
    [Fact]
    public void Decode_InvalidUtf8_ThrowsFormatException() =>
        Assert.Throws<FormatException>(() => ExtendedDnsError.Decode([0, 15, 0x80]));

    /// <summary>The option header and all sibling options count towards the OPT data length.</summary>
    [Fact]
    public void WithExtendedError_CombinedLengthOverflows_RejectsTheOption()
    {
        DnsEdnsOptions options = new(0, 1232, false, [new DnsEdnsOption(65000, new byte[65526])]);
        Assert.Throws<ArgumentException>(() =>
            options.WithExtendedError(ExtendedDnsErrorCodeEnum.Blocked)
        );
    }
}
