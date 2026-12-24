using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Server.Authoritative.Health;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Health;

/// <summary>
///     Exercises TCP availability with disposable loopback sockets and advances a monotonic
///     clock without waiting for the freshness window to elapse.
/// </summary>
public sealed class TcpRecordHealthTests
{
    /// <summary>Checks an address before its first result, on refusal, and after recovery.</summary>
    [Fact]
    public async Task CheckOnceAsync_EndpointStartsListening_RecoversFromRefusedConnection()
    {
        using var listener = new Socket(
            AddressFamily.InterNetwork,
            SocketType.Stream,
            ProtocolType.Tcp
        );
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var endpoint = (IPEndPoint)listener.LocalEndPoint;
        using var health = new TcpRecordHealth([endpoint], TimeProvider.System);

        Assert.False(health.IsHealthy(endpoint.Address));
        await health.CheckOnceAsync(CancellationToken.None);
        Assert.False(health.IsHealthy(endpoint.Address));

        listener.Listen(1);
        await health.CheckOnceAsync(CancellationToken.None);
        Assert.True(health.IsHealthy(endpoint.Address));
        Assert.False(health.IsHealthy(IPAddress.Parse("127.0.0.2")));
    }

    /// <summary>Checks that health becomes unavailable when the last successful probe is stale.</summary>
    [Fact]
    public async Task IsHealthy_ResultReachesThirtySecondsOld_ReportsUnavailable()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        var clock = new ProbeClock();
        using var health = new TcpRecordHealth([endpoint], clock);
        await health.CheckOnceAsync(CancellationToken.None);

        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.True(health.IsHealthy(endpoint.Address));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(health.IsHealthy(endpoint.Address));
    }

    /// <summary>Provides a controlled elapsed time for the health result age check.</summary>
    private sealed class ProbeClock : TimeProvider
    {
        private long timestamp;

        /// <inheritdoc />
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <inheritdoc />
        public override long GetTimestamp() => timestamp;

        /// <summary>Advances the monotonic clock by the specified duration.</summary>
        public void Advance(TimeSpan duration) => timestamp += duration.Ticks;
    }
}
