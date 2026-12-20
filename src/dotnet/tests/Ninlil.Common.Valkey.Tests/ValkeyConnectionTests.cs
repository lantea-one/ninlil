using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Ninlil.Common.Valkey.Extension;
using Ninlil.Dns.Data.EngineHosts;

// Define our namespace.
namespace Ninlil.Common.Valkey.Tests;

/// <summary>
///     Checks optional Valkey registration and host health. The Docker tests exercise startup
///     with an unavailable server and reconnect against the same mapped TCP endpoint.
/// </summary>
public sealed class ValkeyConnectionTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     A host with no Valkey endpoint is healthy and has no connection service.
    /// </summary>
    [Fact]
    public async Task Connect_WithNoConnectionString_RegistersNothingAndStatusIsHealthy()
    {
        using IHost host = BuildHost();
        using CancellationTokenSource deadline = new(TestTimeout);

        await host.StartAsync(deadline.Token);

        Assert.Null(host.Services.GetService<IValkeyConnection>());
        Assert.Equal(HealthStatus.Healthy, await GetValkeyHealthAsync(host));
    }

    /// <summary>
    ///     Only cache invalidation defaults on. A caller can select a namespace without connecting.
    /// </summary>
    [Fact]
    public void Configure_WithCustomPrefix_UsesPrefixAndPreservesFeatureDefaults()
    {
        using IHost host = BuildHost("localhost", "resolver-a");
        IValkeyConnection connection = host.Services.GetRequiredService<IValkeyConnection>();
        ValkeyOptions options = host.Services.GetRequiredService<IOptions<ValkeyOptions>>().Value;

        Assert.Equal("resolver-a:cache", connection.Key("cache"));
        Assert.True(options.EnableCacheInvalidation);
        Assert.False(options.EnableSignalRBackplane);
        Assert.False(options.EnableSharedRateLimit);
        Assert.False(options.EnableSharedForwardedCache);
    }

    /// <summary>
    ///     A configured endpoint that does not answer leaves host startup usable and degrades health.
    /// </summary>
    [Fact]
    [Trait("Category", "RequiresDocker")]
    public async Task Connect_ToStoppedContainer_StatusIsDegradedAndHostStillStarts()
    {
        await using ValkeyHost valkey = new();
        using CancellationTokenSource deadline = new(TestTimeout);
        await valkey.StartAsync(deadline.Token);
        string endpoint = valkey.ConnectionString;
        await valkey.StopAsync(deadline.Token);

        using IHost host = BuildHost(endpoint);

        await host.StartAsync(deadline.Token);

        Assert.True(
            host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested
        );
        Assert.False(host.Services.GetRequiredService<IValkeyConnection>().IsConnected);
        Assert.Equal(HealthStatus.Degraded, await GetValkeyHealthAsync(host));
    }

    /// <summary>
    ///     A server restart raises the reconnect event and restores command access and health.
    /// </summary>
    [Fact]
    [Trait("Category", "RequiresDocker")]
    public async Task Reconnect_AfterContainerRestart_RaisesReconnectedEvent()
    {
        await using ValkeyHost valkey = new();
        using CancellationTokenSource deadline = new(TestTimeout);
        await valkey.StartAsync(deadline.Token);
        await using ValkeyTcpRelay relay = new(valkey.EndPoint);
        using IHost host = BuildHost(valkey.BuildConnectionString(relay.EndPoint));
        await host.StartAsync(deadline.Token);
        IValkeyConnection connection = host.Services.GetRequiredService<IValkeyConnection>();
        await WaitForAsync(() => connection.IsConnected, "Valkey did not establish a connection.");

        await valkey.StopAsync(deadline.Token);
        await WaitForAsync(() => !connection.IsConnected, "Valkey did not detect the outage.");

        // The subscription connection can come up after the command connection at startup.
        // Only a restoration after this outage can prove that the restart worked.
        TaskCompletionSource reconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Reconnected += (_, _) => reconnected.TrySetResult();

        Assert.Equal(HealthStatus.Degraded, await GetValkeyHealthAsync(host));
        Assert.False(reconnected.Task.IsCompleted);

        await valkey.StartAsync(deadline.Token);
        relay.ForwardTo(valkey.EndPoint);
        await WaitForAsync(
            () => reconnected.Task.IsCompleted,
            "Valkey did not raise the reconnect event."
        );

        Assert.True(connection.IsConnected);
        await connection.Database.PingAsync();
        Assert.Equal(HealthStatus.Healthy, await GetValkeyHealthAsync(host));
    }

    /// <summary>Concurrent increments share a total and retain the expiry set by the first caller.</summary>
    [Fact]
    [Trait("Category", "RequiresDocker")]
    public async Task WindowCounter_ConcurrentIncrements_KeepTheFirstExpiryAndReturnDistinctTotals()
    {
        await using ValkeyHost server = new();
        using CancellationTokenSource deadline = new(TestTimeout);
        await server.StartAsync(deadline.Token);
        using IHost host = BuildHost(server.ConnectionString, "window");
        await host.StartAsync(deadline.Token);
        IValkeyConnection connection = host.Services.GetRequiredService<IValkeyConnection>();
        await WaitForAsync(() => connection.IsConnected, "Valkey did not establish a connection.");
        IValkeyWindowCounter counter = host.Services.GetRequiredService<IValkeyWindowCounter>();
        const string suffix = "test:1";
        string key = connection.Key(suffix);
        TimeSpan window = TimeSpan.FromMinutes(5);
        Assert.Equal(1L, await counter.IncrementAsync(suffix, window, deadline.Token));
        Assert.InRange(
            (await connection.Database.KeyTimeToLiveAsync(key)).Value,
            TimeSpan.FromSeconds(1),
            window
        );

        // Shorten the expiry so an incorrect unconditional reset on an increment is observable
        // without waiting on the clock.
        TimeSpan shortened = TimeSpan.FromSeconds(30);
        Assert.True(await connection.Database.KeyExpireAsync(key, shortened));
        long?[] totals = await Task.WhenAll(
            Enumerable
                .Range(0, 4)
                .Select(_ => counter.IncrementAsync(suffix, window, deadline.Token))
        );
        Assert.Equal(new long?[] { 2L, 3L, 4L, 5L }, totals.Order().ToArray());
        Assert.InRange(
            (await connection.Database.KeyTimeToLiveAsync(key)).Value,
            TimeSpan.Zero,
            shortened
        );
    }

    private static IHost BuildHost(string connectionString = null, string keyPrefix = null)
    {
        IHostBuilder builder = new HostBuilder().ConfigureServices(
            (context, services) => services.AddValkey(context.Configuration)
        );

        Dictionary<string, string> values = new();
        if (connectionString is not null)
            values[$"{ValkeyOptions.SectionName}:{nameof(ValkeyOptions.ConnectionString)}"] =
                connectionString;
        if (keyPrefix is not null)
            values[$"{ValkeyOptions.SectionName}:{nameof(ValkeyOptions.KeyPrefix)}"] = keyPrefix;

        builder.ConfigureAppConfiguration(configuration =>
            configuration.AddInMemoryCollection(values)
        );

        return builder.Build();
    }

    private static async Task<HealthStatus> GetValkeyHealthAsync(IHost host)
    {
        HealthReport report = await host
            .Services.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(check => check.Name == "valkey");
        return Assert.Single(report.Entries).Value.Status;
    }

    private static async Task WaitForAsync(Func<bool> condition, string failure)
    {
        long start = Stopwatch.GetTimestamp();

        while (!condition())
        {
            Assert.True(Stopwatch.GetElapsedTime(start) < TestTimeout, failure);
            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }
    }
}
