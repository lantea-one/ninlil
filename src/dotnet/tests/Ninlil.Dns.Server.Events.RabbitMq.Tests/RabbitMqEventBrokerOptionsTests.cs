// Define our namespace.
namespace Ninlil.Dns.Server.Events.RabbitMq.Tests;

/// <summary>
///     This class checks the defaults of <see cref="RabbitMqEventBrokerOptions" />.
/// </summary>
public class RabbitMqEventBrokerOptionsTests
{
    /// <summary>Checks the default local RabbitMQ endpoint and the fanout exchange name.</summary>
    [Fact]
    public void DefaultsAreASensibleLocalBrokerAndAFanoutExchangeName()
    {
        RabbitMqEventBrokerOptions options = new();

        Assert.Equal("localhost", options.HostName);
        Assert.Equal(5672, options.Port);
        Assert.Equal("guest", options.UserName);
        Assert.Equal("guest", options.Password);
        Assert.Equal("/", options.VirtualHost);
        Assert.Equal("ninlil-dns-events", options.ExchangeName);
    }

    /// <summary>Keeps the reconnect backoff ceiling at least as long as the first delay.</summary>
    [Fact]
    public void ReconnectBackoffCeilingIsAtOrAboveTheInitialDelay()
    {
        RabbitMqEventBrokerOptions options = new();

        Assert.True(options.MaxReconnectDelay >= options.InitialReconnectDelay);
    }
}
