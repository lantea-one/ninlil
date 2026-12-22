using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Ninlil.Common.Valkey;
using Ninlil.Common.Valkey.Extension;
using Ninlil.Dns.Data.EngineHosts;
using Ninlil.Dns.Server.Forwarding.Caching;
using Ninlil.Dns.Server.Forwarding.Extension;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Tests;

/// <summary>Exercises independent DNS forwarders with real Valkey connections and a counting UDP upstream.</summary>
public sealed partial class ForwarderQueryResolverTests
{
    /// <summary>
    ///     Checks that Valkey peers share answers and their age only within the same configured
    ///     namespace.
    /// </summary>
    [Fact]
    [Trait("Category", "RequiresDocker")]
    public async Task Valkey_PeersWithTheSameForwarders_ReuseAnswersOnlyWithinTheirNamespace()
    {
        await using ValkeyHost server = new();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(60));
        await server.StartAsync(deadline.Token);
        using IHost writer = await StartCacheHostAsync(server, "shared", deadline.Token);
        using IHost reader = await StartCacheHostAsync(server, "shared", deadline.Token);
        using IHost separate = await StartCacheHostAsync(server, "separate", deadline.Token);
        try
        {
            using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
                BuildPositiveResponse(IPAddress.Loopback)
            );
            await SeedForwarderAsync($"127.0.0.1:{upstream.Port}");
            var first = CreateCachingResolver(
                CreateSharedCache(
                    writer.Services.GetRequiredService<IForwardedResponseSharedStore>()
                )
            );
            var second = CreateCachingResolver(
                CreateSharedCache(
                    reader.Services.GetRequiredService<IForwardedResponseSharedStore>()
                )
            );
            var third = CreateCachingResolver(
                CreateSharedCache(
                    separate.Services.GetRequiredService<IForwardedResponseSharedStore>()
                )
            );
            var a = await first.TryResolveAsync(
                BuildContext(BuildQuery(17, "example.com")),
                deadline.Token
            );
            _cacheClock.Advance(TimeSpan.FromSeconds(20));
            var b = await second.TryResolveAsync(
                BuildContext(BuildQuery(29, "EXAMPLE.com")),
                deadline.Token
            );
            Assert.Equal(1, upstream.QueryCount);
            Assert.Equal(280u, FirstAnswerTtl(b));
            Assert.Equal(29, b.Response.Id);
            Assert.Equal(FirstAnswerAddress(a.Response), FirstAnswerAddress(b.Response));
            await third.TryResolveAsync(
                BuildContext(BuildQuery(35, "example.com")),
                deadline.Token
            );
            Assert.Equal(2, upstream.QueryCount);
        }
        finally
        {
            await separate.StopAsync();
            await reader.StopAsync();
            await writer.StopAsync();
        }
    }

    private static async Task<IHost> StartCacheHostAsync(
        ValkeyHost server,
        string prefix,
        CancellationToken stoppingToken
    )
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string>
                {
                    ["Valkey:ConnectionString"] = server.ConnectionString,
                    ["Valkey:KeyPrefix"] = prefix,
                    ["Valkey:EnableSharedForwardedCache"] = "true",
                }
            )
            .Build();
        IHost host = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddLogging();
                // Register the production store through the forwarding extension. This test runs
                // the Valkey connection alone and builds its two resolvers against the same fake DNS upstream.
                services.AddNinlilDnsServerForwarding(configuration);
                services.RemoveAll<IHostedService>();
                services.AddValkey(configuration);
            })
            .Build();
        try
        {
            await host.StartAsync(stoppingToken);
            var connection = host.Services.GetRequiredService<IValkeyConnection>();
            while (!connection.IsConnected)
                await Task.Delay(10, stoppingToken);
            await connection.Database.PingAsync().WaitAsync(stoppingToken);
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }
}
