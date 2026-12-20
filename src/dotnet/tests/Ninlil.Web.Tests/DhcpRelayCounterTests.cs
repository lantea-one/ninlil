using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dhcp.Common.Enum;
using Ninlil.Dhcp.Common.Statistics;
using Ninlil.Dhcp.Common.Wire;
using Ninlil.Dhcp.Protocol.Dhcpv4;
using Ninlil.Dhcp.Protocol.Dhcpv6;
using Ninlil.Dhcp.Server.Relay;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Exercises mixed DHCP engine and relay registrations on a second test host.</summary>
[Collection(WebTestCollection.Name)]
public class DhcpRelayCounterTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>The shared counters include a packet discarded by the relay.</summary>
    [Fact]
    public async Task MixedMode_DroppedRelayRequest_UpdatesTheSharedCounters()
    {
        using WebApplicationFactory<Program> host = factory.CreateSecondHost(builder =>
            builder
                .UseSetting($"{Dhcpv4RelayOptions.SectionName}:Enable", "true")
                .UseSetting($"{Dhcpv6RelayOptions.SectionName}:Enable", "false")
        );
        using IServiceScope scope = host.Services.CreateScope();
        IServiceProvider services = scope.ServiceProvider;
        IDhcpMessageCounters counters = Assert.Single(services.GetServices<IDhcpMessageCounters>());
        Assert.IsNotType<Dhcpv6RelayAgent>(services.GetRequiredService<IDhcpv6RequestHandler>());
        var relay = Assert.IsType<Dhcpv4RelayAgent>(
            services.GetRequiredService<IDhcpv4RequestHandler>()
        );
        await relay.HandleRequestAsync(
            new Dhcpv4Message { OperationCode = Dhcpv4OperationCodeEnum.BootRequest },
            new IPEndPoint(IPAddress.Loopback, 0),
            CancellationToken.None
        );
        Assert.Equal(1, counters.Drain().V4Relay[(int)DhcpRelayCountEnum.Dropped]);
    }
}
