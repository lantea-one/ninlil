using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Nftables.Extension;

// Define our namespace.
namespace Ninlil.Dns.Server.Nftables.Tests;

/// <summary>Checks startup configuration and platform gates without opening a socket.</summary>
public sealed class NftablesRegistrationTests
{
    private const string Prefix = "DnsServer:Nftables:Rules:0:";

    private static IConfigurationBuilder Enabled() =>
        new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string>
            {
                ["DnsServer:Nftables:Enable"] = "true",
                [Prefix + "Domain"] = "router.example",
                [Prefix + "Table"] = "routes",
                [Prefix + "IPv4Set"] = "v4",
            }
        );

    /// <summary>Default startup leaves the DNS pipeline and hosted services alone.</summary>
    [Fact]
    public void AddNinlilDnsServerNftables_Disabled_RegistersNothing()
    {
        ServiceCollection services = new();
        services.AddNinlilDnsServerNftables(new ConfigurationBuilder().Build());
        Assert.Empty(services);
    }

    /// <summary>Only Linux hosts with the supported native ABI opt in to address capture.</summary>
    [Fact]
    public void AddNinlilDnsServerNftables_Enabled_RegistersOnlyOnSupportedLinux()
    {
        ServiceCollection services = new();
        services.AddNinlilDnsServerNftables(Enabled().Build());
        if (!OperatingSystem.IsLinux() || !Environment.Is64BitProcess)
            Assert.Empty(services);
        else
        {
            Assert.Contains(services, s => s.ServiceType == typeof(IDnsAnswerAddressPolicy));
            Assert.Contains(
                services,
                s => s.ServiceType == typeof(IDnsServerEventSubscriber<DnsQueryAnsweredEvent>)
            );
        }
    }

    /// <summary>An incomplete replacement rule cannot reuse a different domain's destination.</summary>
    [Fact]
    public void AddNinlilDnsServerNftables_PartialOverride_RejectsMixedRuleOnLinux()
    {
        ServiceCollection services = new();
        IConfiguration configuration = Enabled()
            .AddInMemoryCollection(
                new Dictionary<string, string> { [Prefix + "Domain"] = "different.example" }
            )
            .Build();
        if (OperatingSystem.IsLinux() && Environment.Is64BitProcess)
            Assert.Throws<OptionsValidationException>(() =>
                services.AddNinlilDnsServerNftables(configuration)
            );
        else
            Assert.Empty(services.AddNinlilDnsServerNftables(configuration));
    }

    /// <summary>Only exact names and compatible address sets can produce netlink requests.</summary>
    [Theory]
    [InlineData("router.example.", "inet", "v4", "v6", true)]
    [InlineData("router.example", "ip", "v4", null, true)]
    [InlineData("router.example", "ip6", null, "v6", true)]
    [InlineData("router.example", "inet", "same", "same", false)]
    [InlineData("router.example", "inet", null, null, false)]
    [InlineData("router.example", "ip", null, "v6", false)]
    [InlineData("router.example", "ip6", "v4", null, false)]
    [InlineData("router.example", "bridge", "v4", null, false)]
    [InlineData("router.example", "inet", "bad name", null, false)]
    [InlineData("*.example", "inet", "v4", null, false)]
    [InlineData(".", "inet", "v4", null, false)]
    public void IsValidRule_DomainAndSetTypes_MustMatchTable(
        string domain,
        string family,
        string ipv4,
        string ipv6,
        bool valid
    )
    {
        Assert.Equal(
            valid,
            ServiceCollectionNftablesExtension.IsValidRule(
                new NftablesRule
                {
                    Domain = domain,
                    Family = family,
                    Table = "routes",
                    IPv4Set = ipv4,
                    IPv6Set = ipv6,
                }
            )
        );
    }

    /// <summary>Two domains can share a set only if their addresses use the same key width.</summary>
    [Fact]
    public void AddNinlilDnsServerNftables_SameSetForDifferentKeyWidths_RejectsConflictOnLinux()
    {
        ServiceCollection services = new();
        IConfiguration configuration = Enabled().Build();
        configuration["DnsServer:Nftables:Rules:1:Domain"] = "other.example";
        configuration["DnsServer:Nftables:Rules:1:Table"] = "routes";
        configuration["DnsServer:Nftables:Rules:1:IPv6Set"] = "v4";
        if (OperatingSystem.IsLinux() && Environment.Is64BitProcess)
            Assert.Throws<OptionsValidationException>(() =>
                services.AddNinlilDnsServerNftables(configuration)
            );
        else
            Assert.Empty(services.AddNinlilDnsServerNftables(configuration));
    }
}
