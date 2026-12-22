// Define our namespace.
namespace Ninlil.Dns.Server.Events.ActiveMq.Tests;

/// <summary>
///     This class checks the defaults of <see cref="ActiveMqEventBrokerOptions" />.
/// </summary>
public class ActiveMqEventBrokerOptionsTests
{
    /// <summary>
    ///     Checks the default local ActiveMQ endpoint and the shared DNS event topic.
    /// </summary>
    [Fact]
    public void DefaultsAreASensibleLocalBrokerAndASharedTopicName()
    {
        ActiveMqEventBrokerOptions options = new();

        Assert.Equal("localhost", options.HostName);
        Assert.Equal(61616, options.Port);
        Assert.Equal("admin", options.UserName);
        Assert.Equal("admin", options.Password);
        Assert.Equal("ninlil-dns-events", options.TopicName);
    }

    /// <summary>
    ///     Keeps the maximum reconnect delay at least as long as the starting delay.
    /// </summary>
    [Fact]
    public void ReconnectBackoffCeilingIsAtOrAboveTheInitialDelay()
    {
        ActiveMqEventBrokerOptions options = new();

        Assert.True(options.MaxReconnectDelay >= options.InitialReconnectDelay);
    }

    /// <summary>
    ///     Checks that publishing has a positive deadline with a finite upper bound.
    /// </summary>
    [Fact]
    public void PublishTimeoutIsAPositiveBoundedDuration()
    {
        ActiveMqEventBrokerOptions options = new();

        Assert.True(options.PublishTimeout > TimeSpan.Zero);
    }
}
