using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Server.Authoritative.Extension;
using Ninlil.Dns.Server.Authoritative.Health;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Health;

/// <summary>
///     Checks startup validation and provider precedence with the same JSON provider the host uses.
/// </summary>
public sealed class RecordHealthConfigurationTests
{
    private const string Path = "DnsServer:Authoritative:HealthChecks";

    /// <summary>Checks that a provider defining a shorter list removes the old entries.</summary>
    [Fact]
    public void Read_HigherPriorityList_ReplacesEveryLowerPriorityEntry()
    {
        using ConfigurationManager configuration = CreateWithTwoEndpoints();
        AddJson(configuration, """[{"Address":"127.0.0.3","Port":9003}]""");

        Assert.Equal(
            new IPEndPoint(IPAddress.Parse("127.0.0.3"), 9003),
            Assert.Single(RecordHealthConfiguration.Read(configuration))
        );
    }

    /// <summary>Checks that the operator can turn all checks off with an empty list.</summary>
    [Fact]
    public void Read_HigherPriorityEmptyList_ClearsEveryLowerPriorityEntry()
    {
        using ConfigurationManager configuration = CreateWithTwoEndpoints();
        AddJson(configuration, "[]");

        Assert.Empty(RecordHealthConfiguration.Read(configuration));
    }

    /// <summary>Checks that an incomplete override cannot borrow fields from another provider.</summary>
    [Fact]
    public void Read_HigherPriorityPartialEntry_RefusesStartup()
    {
        using ConfigurationManager configuration = CreateWithTwoEndpoints();
        AddJson(configuration, """[{"Address":"127.0.0.3"}]""");

        Assert.Throws<DatabaseStartupRefusedException>(() =>
            RecordHealthConfiguration.Read(configuration)
        );
    }

    /// <summary>Checks that operators must supply a literal unicast address and TCP port.</summary>
    [Theory]
    [InlineData("example.invalid", "443")]
    [InlineData("127.1", "443")]
    [InlineData("0.0.0.0", "443")]
    [InlineData("239.0.1.1", "443")]
    [InlineData("255.255.255.255", "443")]
    [InlineData("::", "443")]
    [InlineData("::ffff:127.0.0.1", "443")]
    [InlineData("ff02::1", "443")]
    [InlineData("fe80::1%1", "443")]
    [InlineData("127.0.0.1", "0")]
    [InlineData("127.0.0.1", "65536")]
    public void AddNinlilDnsServerAuthoritative_InvalidEndpoint_RefusesStartup(
        string address,
        string port
    )
    {
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(
            new Dictionary<string, string>
            {
                [$"{Path}:0:Address"] = address,
                [$"{Path}:0:Port"] = port,
            }
        );

        var services = new ServiceCollection();
        DatabaseStartupRefusedException refusal = Assert.Throws<DatabaseStartupRefusedException>(
            () =>
                services.AddNinlilDnsServerAuthoritative(configuration)
        );
        Assert.Contains(Path, refusal.Message, StringComparison.Ordinal);
    }

    /// <summary>Checks that each address has a single health result even with different spelling.</summary>
    [Fact]
    public void Read_DuplicateAddressWithDifferentPort_RefusesStartup()
    {
        using var configuration = new ConfigurationManager();
        AddJson(
            configuration,
            """[{"Address":"::1","Port":9001},{"Address":"0:0:0:0:0:0:0:1","Port":9002}]"""
        );

        Assert.Throws<DatabaseStartupRefusedException>(() =>
            RecordHealthConfiguration.Read(configuration)
        );
    }

    /// <summary>Ensures that loading a large list cannot create an unbounded probe workload.</summary>
    [Fact]
    public void Read_MoreThanThirtyTwoEndpoints_RefusesStartup()
    {
        using var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(
            Enumerable
                .Range(0, 33)
                .SelectMany(index => new Dictionary<string, string>
                {
                    [$"{Path}:{index}:Address"] = $"127.0.0.{index + 1}",
                    [$"{Path}:{index}:Port"] = "443",
                })
        );

        Assert.Throws<DatabaseStartupRefusedException>(() =>
            RecordHealthConfiguration.Read(configuration)
        );
    }

    /// <summary>Checks that no targets are healthy without explicit configuration.</summary>
    [Fact]
    public void AddNinlilDnsServerAuthoritative_NoList_RegistersUnavailableHealth()
    {
        using var configuration = new ConfigurationManager();
        var services = new ServiceCollection();
        services.AddNinlilDnsServerAuthoritative(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();
        IRecordHealth health = Assert.IsAssignableFrom<IRecordHealth>(
            provider.GetService<IRecordHealth>()
        );

        Assert.False(health.IsHealthy(IPAddress.Loopback));
    }

    private static ConfigurationManager CreateWithTwoEndpoints()
    {
        var configuration = new ConfigurationManager();
        AddJson(
            configuration,
            """[{"Address":"127.0.0.1","Port":9001},{"Address":"127.0.0.2","Port":9002}]"""
        );
        return configuration;
    }

    private static void AddJson(ConfigurationManager configuration, string list)
    {
        string json = "{\"DnsServer\":{\"Authoritative\":{\"HealthChecks\":" + list + "}}}";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        configuration.AddJsonStream(stream);
    }
}
