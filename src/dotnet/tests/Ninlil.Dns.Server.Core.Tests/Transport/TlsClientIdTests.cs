using Ninlil.Dns.Server.Core.Transport;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests.Transport;

/// <summary>
///     Exercises the hostname boundaries shared by DoT and DoQ without a platform TLS stack.
/// </summary>
public sealed class TlsClientIdTests
{
    /// <summary>Only a single hostname label under the exact suffix supplies an identifier.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("dns.example", null)]
    [InlineData("a.b.dns.example", null)]
    [InlineData("kid1.otherdns.example", null)]
    [InlineData("kid1.dns.example.invalid", null)]
    [InlineData("kid1.dns.example..", null)]
    [InlineData("kid1_.dns.example", null)]
    [InlineData("-kid1.dns.example", null)]
    [InlineData("kid1-.dns.example", null)]
    [InlineData("KID-1.Dns.Example.", "kid-1")]
    public void FromServerName_MatchesOneExactLabel(string host, string expected) =>
        Assert.Equal(expected, TlsClientId.FromServerName(host, "dns.example."));

    /// <summary>Invalid bases cannot opt connections into label matching.</summary>
    [Theory]
    [InlineData("*.dns.example")]
    [InlineData("192.0.2.1")]
    [InlineData("::1")]
    [InlineData(".")]
    [InlineData("dns..example")]
    [InlineData("dns.example..")]
    [InlineData("https://dns.example")]
    [InlineData("dns.example:853")]
    [InlineData("é.example")]
    public void IsValidBaseName_InvalidBase_DisablesMatching(string suffix)
    {
        Assert.False(TlsClientId.IsValidBaseName(suffix));
        Assert.Null(TlsClientId.FromServerName("kid1." + suffix, suffix));
    }

    /// <summary>Leave room for one client label and its separator in the complete DNS name.</summary>
    [Fact]
    public void FromServerName_LengthLimits_RespectLabelAndNameBounds()
    {
        string label = new('a', 63);
        string suffix = $"{label}.{label}.{label}.{new string('b', 59)}";
        Assert.True(TlsClientId.IsValidBaseName(""));
        Assert.Equal("kid1", TlsClientId.FromServerName("kid1.dns.example", " dns.example "));
        Assert.Equal("x", TlsClientId.FromServerName("X." + suffix, suffix));
        Assert.False(TlsClientId.IsValidBaseName(suffix + "a"));
        Assert.Null(TlsClientId.FromServerName("xx." + suffix, suffix));
        Assert.Null(TlsClientId.FromServerName(label + "a.example", "example"));
    }
}
