using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Tsig.Extension;
using Ninlil.Dns.Server.Tsig.Gss;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     Checks GSS registration with the production TSIG extension and in-memory configuration.
///     A server that uses only HMAC must not need Kerberos credentials or native libraries.
/// </summary>
public sealed class GssRegistrationTests
{
    /// <summary>Checks that default registration does not enable GSS negotiation.</summary>
    [Fact]
    public void Register_DefaultSettings_LeavesNegotiationDisabled()
    {
        ServiceCollection services = new();
        services.AddNinlilDnsServerTsig(new ConfigurationManager());
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<GssContextStore>());
        Assert.Null(provider.GetService<IGssSecurityContextFactory>());
        Assert.Empty(provider.GetServices<IDnsQueryResolver>());
    }

    /// <summary>Checks that explicit enablement requires a configured keytab.</summary>
    [Fact]
    public void Register_EnabledWithoutKeytab_RejectsDefaultCredentials()
    {
        ConfigurationManager configuration = new();
        configuration["DnsServer:Tsig:Gss:Enable"] = "true";
        ServiceCollection services = new();
        services.AddNinlilDnsServerTsig(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();
        if (OperatingSystem.IsLinux())
            Assert.Throws<InvalidOperationException>(() =>
                provider.GetRequiredService<IGssSecurityContextFactory>()
            );
        else
            Assert.Throws<PlatformNotSupportedException>(() =>
                provider.GetRequiredService<IGssSecurityContextFactory>()
            );
    }

    /// <summary>Rejects a configured context capacity of zero or less.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void Register_NonpositiveCapacity_RejectsConfiguration(string value)
    {
        ConfigurationManager configuration = new();
        configuration["DnsServer:Tsig:Gss:Enable"] = "true";
        configuration["DnsServer:Tsig:Gss:MaxContexts"] = value;
        ServiceCollection services = new();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            services.AddNinlilDnsServerTsig(configuration)
        );
    }
}
