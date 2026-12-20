using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Extension;
using Ninlil.Dns.Server.ClientIdentity.Presence;

// Define our namespace.
namespace Ninlil.Dns.Server.ClientIdentity.Tests;

/// <summary>Exercises the retention sweep against a temporary SQLite registry and a fixed clock.</summary>
public sealed class DiscoveredClientRetentionServiceTests : IAsyncLifetime
{
    private readonly string databasePath = Path.Combine(
        Path.GetTempPath(),
        $"discovery-{Guid.NewGuid()}.sqlite3"
    );
    private readonly ManualTimeProvider clock = new();
    private readonly ClientPresenceOptions options = new();
    private IHost host;
    private DiscoveredClientRetentionService service;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration["Storage:ConnectionString"] = $"Data Source={databasePath}";
        builder.Services.AddNinlilDnsEntityFrameworkCore(builder.Configuration);
        host = builder.Build();
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<NinlilDnsContext>()
            .Database.EnsureCreatedAsync();
        service = new(
            host.Services.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor<ClientPresenceOptions>(options),
            NullLogger<DiscoveredClientRetentionService>.Instance,
            clock
        );
    }

    /// <inheritdoc />
    public Task DisposeAsync()
    {
        service.Dispose();
        host.Dispose();
        TemporaryFiles.DeleteSqliteDatabase(databasePath);
        return Task.CompletedTask;
    }

    /// <summary>A fresh second address protects the whole device, including at the exact cutoff.</summary>
    [Fact]
    public async Task SweepAsync_MixedOriginsAndSightings_RemovesOnlyUnacknowledgedStaleDiscoveries()
    {
        Assert.Equal(TimeSpan.FromDays(30), options.DiscoveredDeviceRetention);
        Guid expired = await AddAsync(DnsClientOriginEnum.Discovered, false, 31);
        Guid acknowledged = await AddAsync(DnsClientOriginEnum.Discovered, true, 31);
        Guid manual = await AddAsync(DnsClientOriginEnum.Manual, false, 31);
        Guid dhcp = await AddAsync(DnsClientOriginEnum.Dhcp, false, 31);
        Guid dual = await AddAsync(DnsClientOriginEnum.Discovered, false, 45, 30);
        Guid unseen = await AddAsync(DnsClientOriginEnum.Discovered, false, (int?)null);

        HashSet<Type> changed = [];
        using IDisposable subscription = host
            .Services.GetRequiredService<IEntityChangeNotifier>()
            .Subscribe([], types => changed.UnionWith(types));
        Assert.Equal(1, await service.SweepAsync());
        Assert.Contains(typeof(DnsClientEntity), changed);
        Assert.Contains(typeof(DnsClientAddressEntity), changed);
        Assert.Equal(0, await service.SweepAsync());
        await using AsyncServiceScope read = host.Services.CreateAsyncScope();
        IDnsClientRepository clients =
            read.ServiceProvider.GetRequiredService<IDnsClientRepository>();
        Assert.Null(await clients.GetByIdAsync(expired));
        Assert.Empty(
            await read
                .ServiceProvider.GetRequiredService<IDnsClientAddressRepository>()
                .ListByClientIdAsync(expired)
        );
        foreach (Guid id in new[] { acknowledged, manual, dhcp, dual, unseen })
            Assert.NotNull(await clients.GetByIdAsync(id));
    }

    /// <summary>Changing retention to zero suspends deletion without a restart.</summary>
    [Fact]
    public async Task SweepAsync_ZeroRetention_KeepsOldDevicesUntilReenabled()
    {
        await AddAsync(DnsClientOriginEnum.Discovered, false, 90);
        options.DiscoveredDeviceRetention = TimeSpan.Zero;
        Assert.Equal(0, await service.SweepAsync());
        options.DiscoveredDeviceRetention = TimeSpan.FromDays(60);
        Assert.Equal(1, await service.SweepAsync());
    }

    private async Task<Guid> AddAsync(
        DnsClientOriginEnum origin,
        bool acknowledged,
        params int?[] ages
    )
    {
        await using AsyncServiceScope write = host.Services.CreateAsyncScope();
        DnsClientEntity client = new()
        {
            Id = Guid.NewGuid(),
            Origin = origin,
            IsAcknowledged = acknowledged,
        };
        await write.ServiceProvider.GetRequiredService<IDnsClientRepository>().AddAsync(client);
        foreach (int? days in ages)
        {
            await write
                .ServiceProvider.GetRequiredService<IDnsClientAddressRepository>()
                .AddAsync(
                    new DnsClientAddressEntity
                    {
                        Id = Guid.NewGuid(),
                        ClientId = client.Id,
                        ClientIdentifier = Guid.NewGuid().ToString("N"),
                        FirstSeenUtc = clock.GetUtcNow().AddDays(-100),
                        LastSeenUtc = days is int age ? clock.GetUtcNow().AddDays(-age) : null,
                    }
                );
        }
        await write.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return client.Id;
    }
}
