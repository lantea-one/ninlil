using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dhcp.Server.Core.Extension;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Tests;

/// <summary>Checks configuration binding outside the REST API so invalid timeouts cannot reach the DHCPv4 listener.</summary>
public sealed class DhcpProbeConfigurationTests
{
    /// <summary>Ping requires a positive timeout that fits its millisecond counter.</summary>
    [Theory]
    [InlineData("-00:00:01")]
    [InlineData("00:00:00.0009999")]
    [InlineData("25.00:00:00")]
    public void Bind_WithAnInvalidProbeTimeout_RejectsTheConfiguration(string timeout)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string>
                {
                    [$"{DhcpServerOptions.SectionName}:AddressConflictProbeTimeout"] = timeout,
                }
            )
            .Build();
        using ServiceProvider services = new ServiceCollection()
            .AddNinlilDhcpServerCore(config)
            .BuildServiceProvider();
        Assert.Throws<OptionsValidationException>(() =>
            services.GetRequiredService<IOptions<DhcpServerOptions>>().Value
        );
    }
}
