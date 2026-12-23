using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Forwarding.Caching;
using Ninlil.Dns.Server.Forwarding.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Tests;

/// <summary>
///     Starts and stops independent hosts with a temporary data directory and a shared
///     on-disk key ring. A manual clock accounts for time while the host is stopped.
/// </summary>
public partial class ForwardedResponseCacheTests
{
    private IHost SnapshotHost(DirectoryInfo directory, ForwardedResponseCache cache)
    {
        HostApplicationBuilder builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Services.AddHostedService(_ => new ForwardedCacheSnapshot(
            directory.FullName,
            cache,
            new StaticOptionsMonitor<ForwardingOptions>(_forwardingOptions),
            DataProtectionProvider.Create(directory),
            NullLogger<ForwardedCacheSnapshot>.Instance
        ));
        return builder.Build();
    }

    private void SeedSnapshotEntry(
        ForwardedResponseCache cache,
        DnsMessage query,
        ForwardedResponseCacheKey key,
        uint ttl
    )
    {
        DnsMessage response = Positive(key.Name.ToString(), ttl);
        response.Questions.AddRange(query.Questions);
        Assert.True(cache.TryStore(key, response, isSecure: key.Validated));
    }

    /// <summary>Only fresh entries with matching validation, upstream and subnet keys survive.</summary>
    [Fact]
    public async Task Snapshot_GracefulRestart_PreservesAgeAndCacheIsolation()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            _forwardingOptions.PersistCache = true;
            _forwardingOptions.MaximumCacheTimeToLive = TimeSpan.FromSeconds(90);
            DnsMessage query = Query("private.example", dnssecOk: true);
            var key = Key(query, ["group:office\ntls://secret.example"]) with
            {
                ClientSubnet = "00011800C00002",
                Validated = true,
                ValidationPolicy = "test-policy",
            };
            ForwardedResponseCache first = CreateCache();
            using (IHost host = SnapshotHost(directory, first))
            {
                await host.StartAsync();
                SeedSnapshotEntry(first, query, key, 600);
                SeedSnapshotEntry(first, query, key with { ValidationPolicy = null }, 600);
                SeedSnapshotEntry(first, query, key with { ClientSubnet = null }, 5);
                await host.StopAsync();
            }

            string path = Path.Combine(directory.FullName, "forwarded-cache.bin");
            Assert.True(File.Exists(path));
            Assert.DoesNotContain(
                "secret.example",
                Encoding.UTF8.GetString(await File.ReadAllBytesAsync(path))
            );
            if (!OperatingSystem.IsWindows())
                Assert.Equal(
                    UnixFileMode.UserRead | UnixFileMode.UserWrite,
                    File.GetUnixFileMode(path)
                );

            _clock.Advance(TimeSpan.FromSeconds(30));
            ForwardedResponseCache second = CreateCache();
            using IHost restarted = SnapshotHost(directory, second);
            await restarted.StartAsync();
            Assert.False(File.Exists(path));
            Assert.Single(second.FreshEntries());
            Assert.Null(second.TryGet(key with { ClientSubnet = null }, query));
            Assert.Null(second.TryGet(key with { ValidationPolicy = "different" }, query));
            Assert.Null(second.TryGet(key with { UpstreamSet = "global" }, query));
            DnsMessage hit = second.TryGet(key, query);
            Assert.True(hit.AuthenticData);
            Assert.Equal(60u, Assert.Single(hit.Answers).TimeToLive);
            _clock.Advance(TimeSpan.FromSeconds(60));
            Assert.Null(second.TryGet(key, query));
            await restarted.StopAsync();
            Assert.False(File.Exists(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Corruption, a smaller capacity or disabling persistence cannot repopulate a flushed cache.</summary>
    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 0)]
    [InlineData(false, true, 0)]
    public async Task Snapshot_Restore_RespectsCapacityOptOutAndIntegrity(
        bool corrupt,
        bool disable,
        int expected
    )
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            _forwardingOptions.PersistCache = true;
            ForwardedResponseCache first = CreateCache();
            using (IHost host = SnapshotHost(directory, first))
            {
                await host.StartAsync();
                foreach (string name in new[] { "one.example", "two.example" })
                {
                    DnsMessage query = Query(name);
                    SeedSnapshotEntry(first, query, Key(query), 60);
                }
                await host.StopAsync();
            }
            string path = Path.Combine(directory.FullName, "forwarded-cache.bin");
            if (corrupt)
                await File.WriteAllBytesAsync(path, [1, 2, 3]);

            _forwardingOptions.MaxCacheEntries = 1;
            _forwardingOptions.PersistCache = !disable;
            ForwardedResponseCache second = CreateCache();
            using IHost restarted = SnapshotHost(directory, second);
            await restarted.StartAsync();
            Assert.Equal(expected, second.Flush());
            await restarted.StopAsync();
            Assert.False(File.Exists(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>The default leaves no forwarding snapshot even with a warm cache.</summary>
    [Fact]
    public async Task Snapshot_DefaultSettings_WritesNoFile()
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory();
        try
        {
            ForwardedResponseCache cache = CreateCache();
            using IHost host = SnapshotHost(directory, cache);
            await host.StartAsync();
            DnsMessage request = Query("example.com");
            SeedSnapshotEntry(cache, request, Key(request), 300);
            await host.StopAsync();
            Assert.False(File.Exists(Path.Combine(directory.FullName, "forwarded-cache.bin")));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
