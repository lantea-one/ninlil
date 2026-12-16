using Ninlil.Dns.Server.Tsig.Gss;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>Checks explicit acceptor identity and keytab configuration before native credential acquisition.</summary>
public sealed class MitGssSecurityContextTests
{
    /// <summary>Invalid credential selectors must never resolve to a machine's default identity.</summary>
    [Theory]
    [InlineData("", "DNS/dns.example@EXAMPLE")]
    [InlineData("relative.keytab", "DNS/dns.example@EXAMPLE")]
    [InlineData("/run/service.keytab\0other", "DNS/dns.example@EXAMPLE")]
    [InlineData("/run/service.keytab", "")]
    [InlineData("/run/service.keytab", "DNS/dns.example")]
    [InlineData("/run/service.keytab", "DNS/dns.example@EXAMPLE\0other")]
    public void Create_WithAnInvalidCredentialSelector_RejectsTheConfiguration(
        string keytab,
        string principal
    ) =>
        Assert.ThrowsAny<ArgumentException>(() =>
            new MitGssSecurityContextFactory(keytab, principal)
        );
}
