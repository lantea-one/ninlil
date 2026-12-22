using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Extension;
using Ninlil.Dns.Server.ClientIdentity.Presence;
using Ninlil.Dns.Server.Core.ClientIdentity;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.ClientIdentity.Tests;

/// <summary>
///     This class covers <see cref="ClientPresenceTracker" /> and
///     <see cref="ClientPresenceFlushService" /> together against a temporary SQLite database: each
///     sighting kind reaching the right stored address, family-safe address updates, source
///     addresses resolved through <see cref="IClientIdentityResolver" />, and sightings that must
///     never move presence backwards. A recording publisher checks discovery and offline sweeps.
/// </summary>
public sealed class ClientPresenceFlushServiceTests : IAsyncLifetime
{
    private readonly RecordingPublisher _publisher = new();

    /// <summary>Records the events published by a flush or offline sweep.</summary>
    private sealed class RecordingPublisher : IDnsServerEventPublisher
    {
        /// <summary>The events in publication order.</summary>
        public List<IDnsServerEvent> Events { get; } = [];

        /// <inheritdoc />
        public void Publish(IDnsServerEvent domainEvent) => Events.Add(domainEvent);
    }

    private async Task<Guid> SeedSeenAsync(
        DateTimeOffset lastSeen,
        bool favorite,
        string ip = "192.0.2.10"
    )
    {
        Guid id = Assert.Single(await SeedDeviceAsync((Mac, InternetProtocolVersionEnum.IPv4)));
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        var addresses = scope.ServiceProvider.GetRequiredService<IDnsClientAddressRepository>();
        var clients = scope.ServiceProvider.GetRequiredService<IDnsClientRepository>();
        DnsClientAddressEntity row = await addresses.GetByIdAsync(id);
        row.LastSeenUtc = lastSeen;
        row.Address = ip;
        addresses.Update(row);
        DnsClientEntity client = await clients.GetByIdAsync(row.ClientId);
        client.IsFavorite = favorite;
        client.DisplayName = "Workstation";
        clients.Update(client);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return client.Id;
    }

    /// <summary>A fresh sighting after a gap announces the return of a favourite.</summary>
    [Fact]
    public async Task Flush_ForAFavoriteLastSeenBeforeTheWindow_PublishesClientCameOnline()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid clientId = await SeedSeenAsync(now.AddHours(-1), true);
        _tracker.RecordIdentity(
            Mac,
            InternetProtocolVersionEnum.IPv4,
            IPAddress.Parse("192.0.2.10"),
            now
        );
        await _flush.FlushAsync();
        Assert.Equal(
            new ClientCameOnlineEvent(now, clientId, "Workstation", Mac, "192.0.2.10"),
            Assert.Single(_publisher.Events)
        );
    }

    private ClientPresenceTransitionService CreateSweep() =>
        new(
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            _flush,
            new StaticOptionsMonitor<ClientPresenceOptions>(_options),
            NullLogger<ClientPresenceTransitionService>.Instance
        );

    /// <summary>The exact online boundary belongs only to the next sweep, even after restart.</summary>
    [Fact]
    public async Task Sweep_WhenLastSightingCrossesCutoff_PublishesOnce()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid id = await SeedSeenAsync(now - _options.OnlineWindow, true);
        using ClientPresenceTransitionService service = CreateSweep();
        Assert.Equal(0, await service.SweepAsync(now - _options.FlushInterval, now));
        using ClientPresenceTransitionService restarted = CreateSweep();
        DateTimeOffset next = now + _options.FlushInterval;
        Assert.Equal(1, await restarted.SweepAsync(now, next));
        Assert.Equal(0, await restarted.SweepAsync(next, next + _options.FlushInterval));
        Assert.Equal(
            new ClientWentOfflineEvent(next, id, "Workstation", Mac, "192.0.2.10"),
            Assert.Single(_publisher.Events)
        );
    }

    /// <summary>A sighting waiting for the next flush takes precedence over a stale candidate.</summary>
    [Fact]
    public async Task Sweep_WithABufferedSighting_DoesNotAnnounceDeparture()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await SeedSeenAsync(now - _options.OnlineWindow, true);
        _tracker.RecordIdentity(
            Mac,
            InternetProtocolVersionEnum.IPv4,
            IPAddress.Parse("192.0.2.10"),
            now
        );
        using ClientPresenceTransitionService service = CreateSweep();
        Assert.Equal(0, await service.SweepAsync(now, now + _options.FlushInterval));
        Assert.Empty(_publisher.Events);
    }

    /// <summary>A device stays online while any of its identities is active.</summary>
    [Fact]
    public async Task Sweep_WithARecentSiblingAddress_DoesNotPublishOfflineOrReturn()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid clientId = await SeedSeenAsync(now - _options.OnlineWindow, true);
        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            await scope
                .ServiceProvider.GetRequiredService<IDnsClientAddressRepository>()
                .AddAsync(
                    new DnsClientAddressEntity
                    {
                        Id = Guid.NewGuid(),
                        ClientId = clientId,
                        ClientIdentifier = "00:03:00:01:aa:bb:cc:dd:ee:01",
                        ProtocolVersion = InternetProtocolVersionEnum.IPv6,
                        Address = "2001:db8::1",
                        CreatedAtUtc = now,
                        FirstSeenUtc = now,
                        LastSeenUtc = now,
                    }
                );
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        using ClientPresenceTransitionService service = CreateSweep();
        Assert.Equal(0, await service.SweepAsync(now, now + _options.FlushInterval));
        _tracker.RecordIdentity(
            Mac,
            InternetProtocolVersionEnum.IPv4,
            IPAddress.Parse("192.0.2.10"),
            now
        );
        await _flush.FlushAsync();
        Assert.Empty(_publisher.Events);
    }

    /// <summary>The device's new address appears once, even with repeated sightings.</summary>
    [Fact]
    public async Task Flush_ForAFavoriteWithANewAddress_PublishesOnlyTheChange()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid id = await SeedSeenAsync(now.AddMinutes(-1), true);
        foreach (int seconds in new[] { 0, 1 })
        {
            _tracker.RecordIdentity(
                Mac,
                InternetProtocolVersionEnum.IPv4,
                IPAddress.Parse("192.0.2.11"),
                now.AddSeconds(seconds)
            );
            await _flush.FlushAsync();
        }
        Assert.Equal(
            new ClientAddressChangedEvent(now, id, "Workstation", Mac, "192.0.2.11"),
            Assert.Single(_publisher.Events)
        );
    }

    /// <summary>Non-favourites can go quiet and return at a new IP without state alerts.</summary>
    [Fact]
    public async Task SweepAndFlush_ForANonFavorite_PublishNoTransitions()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await SeedSeenAsync(now - _options.OnlineWindow, false);
        using ClientPresenceTransitionService service = CreateSweep();
        Assert.Equal(0, await service.SweepAsync(now, now + _options.FlushInterval));
        _tracker.RecordIdentity(
            Mac,
            InternetProtocolVersionEnum.IPv4,
            IPAddress.Parse("192.0.2.11"),
            now
        );
        Assert.Equal(1, await _flush.FlushAsync());
        Assert.Empty(_publisher.Events);
    }

    /// <summary>Manual registrations do not end the silent baseline. Later batches alert once per new MAC.</summary>
    [Fact]
    public async Task Flush_AfterSilentDiscoveryBatch_PublishesOneEventPerNewDevice()
    {
        await SeedSeenAsync(DateTimeOffset.UtcNow, false);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        void Observe(int suffix) =>
            _tracker.RecordHardwareAddress(
                Convert.FromHexString($"AABBCCDDEE{suffix:X2}"),
                IPAddress.Parse($"192.0.2.{suffix}"),
                now
            );
        Observe(2);
        Observe(3);
        Assert.Equal(2, await _flush.FlushAsync());
        Assert.Empty(_publisher.Events);
        Observe(3);
        Observe(4);
        Observe(4);
        Observe(5);
        Assert.Equal(2, await _flush.FlushAsync());
        Assert.Equal(2, _publisher.Events.Count);
        var alerts = _publisher
            .Events.Select(e => Assert.IsType<ClientDiscoveredEvent>(e))
            .ToList();
        Assert.Equal(new[] { "192.0.2.4", "192.0.2.5" }, alerts.Select(e => e.Address).Order());
        Assert.Equal(2, alerts.Select(e => e.ClientId).Distinct().Count());
        Assert.All(alerts, e => Assert.Equal(now, e.OccurredAtUtc));
    }

    /// <summary>A sample MAC address.</summary>
    private const string Mac = "aa:bb:cc:dd:ee:01";

    /// <summary>The temporary database file for this test.</summary>
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-dns-presence-tests-{Guid.NewGuid()}.sqlite3"
    );

    /// <summary>The resolver source-address sightings are resolved through.</summary>
    private readonly FakeResolver _resolver = new();

    /// <summary>The tracker sightings are recorded into.</summary>
    private readonly ClientPresenceTracker _tracker = new();

    /// <summary>The live options observed by the test service.</summary>
    private readonly ClientPresenceOptions _options = new();

    /// <summary>The host providing the Entity Framework repositories.</summary>
    private IHost _host;

    /// <summary>The service under test.</summary>
    private ClientPresenceFlushService _flush;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration["Storage:ConnectionString"] = $"Data Source={_databasePath}";
        builder.Services.AddNinlilDnsEntityFrameworkCore(builder.Configuration);
        builder.Services.AddSingleton<IClientIdentityResolver>(_resolver);
        builder.Services.AddSingleton<IDnsServerEventPublisher>(_publisher);
        _host = builder.Build();

        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        await scope
            .ServiceProvider.GetRequiredService<NinlilDnsContext>()
            .Database.EnsureCreatedAsync();

        _flush = new ClientPresenceFlushService(
            _tracker,
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor<ClientPresenceOptions>(_options),
            NullLogger<ClientPresenceFlushService>.Instance
        );
    }

    /// <inheritdoc />
    public Task DisposeAsync()
    {
        _host.Dispose();
        TemporaryFiles.DeleteSqliteDatabase(_databasePath);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     This method registers a device with the given addresses and returns their row ids.
    /// </summary>
    private async Task<Guid[]> SeedDeviceAsync(
        params (string Identifier, InternetProtocolVersionEnum Version)[] identities
    )
    {
        DateTimeOffset now = DateTimeOffset.UtcNow.AddDays(-1);
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        DnsClientEntity device = new() { Id = Guid.NewGuid(), CreatedAtUtc = now };
        await scope.ServiceProvider.GetRequiredService<IDnsClientRepository>().AddAsync(device);

        List<Guid> ids = [];
        foreach ((string identifier, InternetProtocolVersionEnum version) in identities)
        {
            DnsClientAddressEntity address = new()
            {
                Id = Guid.NewGuid(),
                ClientId = device.Id,
                ClientIdentifier = identifier,
                ProtocolVersion = version,
                FirstSeenUtc = now,
                CreatedAtUtc = now,
            };
            await scope
                .ServiceProvider.GetRequiredService<IDnsClientAddressRepository>()
                .AddAsync(address);
            ids.Add(address.Id);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return [.. ids];
    }

    /// <summary>
    ///     This method reads one address row back through a fresh scope.
    /// </summary>
    private async Task<DnsClientAddressEntity> ReadAsync(Guid id)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<IDnsClientAddressRepository>()
            .GetByIdAsync(id);
    }

    /// <summary>
    ///     This test checks that a flush that advances presence raises no entity-change signal, so
    ///     the client directory is not reloaded every flush, while an ordinary save of an address
    ///     row (the seeding here) still does.
    /// </summary>
    [Fact]
    public async Task AFlushThatAdvancesPresenceRaisesNoChangeSignal()
    {
        List<Type> signalled = [];
        using IDisposable subscription = _host
            .Services.GetRequiredService<IEntityChangeNotifier>()
            .Subscribe([typeof(DnsClientAddressEntity)], types => signalled.AddRange(types));
        Guid[] ids = await SeedDeviceAsync((Mac, InternetProtocolVersionEnum.IPv4));
        Assert.Single(signalled);

        _tracker.RecordIdentity(
            Mac,
            InternetProtocolVersionEnum.IPv4,
            IPAddress.Parse("192.0.2.10"),
            DateTimeOffset.UtcNow
        );

        Assert.Equal(1, await _flush.FlushAsync());

        DnsClientAddressEntity row = await ReadAsync(ids[0]);
        Assert.NotNull(row.LastSeenUtc);
        Assert.Single(signalled);
    }

    /// <summary>
    ///     This test checks that an identity sighting advances its address row's presence and address,
    ///     matching the identifier case-insensitively.
    /// </summary>
    [Fact]
    public async Task AnIdentitySightingAdvancesItsAddress()
    {
        Guid[] ids = await SeedDeviceAsync((Mac, InternetProtocolVersionEnum.IPv4));
        DateTimeOffset seen = DateTimeOffset.UtcNow;

        _tracker.RecordIdentity(
            Mac.ToUpperInvariant(),
            InternetProtocolVersionEnum.IPv4,
            IPAddress.Parse("192.0.2.20"),
            seen
        );

        Assert.Equal(1, await _flush.FlushAsync());
        DnsClientAddressEntity row = await ReadAsync(ids[0]);
        Assert.Equal(seen, row.LastSeenUtc);
        Assert.Equal("192.0.2.20", row.Address);
    }

    /// <summary>
    ///     This test checks that a neighbor-table MAC sighting reaches both of a dual-stack device's
    ///     addresses (the IPv4 MAC and an IPv6 DUID-LL embedding it), while its IPv4 address is
    ///     recorded only on the IPv4 row.
    /// </summary>
    [Fact]
    public async Task AHardwareSightingReachesEveryAddressEmbeddingThatMac()
    {
        Guid[] ids = await SeedDeviceAsync(
            (Mac, InternetProtocolVersionEnum.IPv4),
            ("00:03:00:01:" + Mac, InternetProtocolVersionEnum.IPv6)
        );
        DateTimeOffset seen = DateTimeOffset.UtcNow;

        _tracker.RecordHardwareAddress(
            Convert.FromHexString("aabbccddee01"),
            IPAddress.Parse("192.0.2.21"),
            seen
        );

        Assert.Equal(2, await _flush.FlushAsync());
        DnsClientAddressEntity v4 = await ReadAsync(ids[0]);
        DnsClientAddressEntity v6 = await ReadAsync(ids[1]);
        Assert.Equal(seen, v4.LastSeenUtc);
        Assert.Equal("192.0.2.21", v4.Address);
        Assert.Equal(seen, v6.LastSeenUtc);
        Assert.Null(v6.Address);
    }

    /// <summary>
    ///     This test checks that a MAC seen over both IPv4 and IPv6, with the IPv6 sighting newer,
    ///     still gives the IPv4 identity its IPv4 address and the IPv6 identity its IPv6 address,
    ///     rather than the newest sighting shadowing the other family.
    /// </summary>
    [Fact]
    public async Task ADualStackHardwareSightingGivesEachFamilyItsOwnAddress()
    {
        Guid[] ids = await SeedDeviceAsync(
            (Mac, InternetProtocolVersionEnum.IPv4),
            ("00:03:00:01:" + Mac, InternetProtocolVersionEnum.IPv6)
        );
        byte[] mac = Convert.FromHexString("aabbccddee01");
        DateTimeOffset seen = DateTimeOffset.UtcNow;

        _tracker.RecordHardwareAddress(mac, IPAddress.Parse("192.0.2.23"), seen);
        _tracker.RecordHardwareAddress(mac, IPAddress.Parse("2001:db8::23"), seen.AddSeconds(1));

        Assert.Equal(2, await _flush.FlushAsync());
        DnsClientAddressEntity v4 = await ReadAsync(ids[0]);
        DnsClientAddressEntity v6 = await ReadAsync(ids[1]);
        Assert.Equal("192.0.2.23", v4.Address);
        Assert.Equal(seen.AddSeconds(1), v4.LastSeenUtc);
        Assert.Equal("2001:db8::23", v6.Address);
    }

    /// <summary>
    ///     This test checks that a DNS source-address sighting, including one in IPv4-mapped form
    ///     from a dual-stack listener, is resolved to its identity at flush time.
    /// </summary>
    [Fact]
    public async Task ASourceAddressSightingIsResolvedAtFlushTime()
    {
        Guid[] ids = await SeedDeviceAsync((Mac, InternetProtocolVersionEnum.IPv4));
        _resolver.Map(IPAddress.Parse("192.0.2.22"), Mac, InternetProtocolVersionEnum.IPv4);
        DateTimeOffset seen = DateTimeOffset.UtcNow;

        _tracker.RecordSourceAddress(IPAddress.Parse("::ffff:192.0.2.22"), seen);

        Assert.Equal(1, await _flush.FlushAsync());
        DnsClientAddressEntity row = await ReadAsync(ids[0]);
        Assert.Equal(seen, row.LastSeenUtc);
        Assert.Equal("192.0.2.22", row.Address);
    }

    /// <summary>
    ///     This test checks that an older sighting never moves presence backwards.
    /// </summary>
    [Fact]
    public async Task AnOlderSightingNeverMovesPresenceBackwards()
    {
        Guid[] ids = await SeedDeviceAsync((Mac, InternetProtocolVersionEnum.IPv4));
        DateTimeOffset newer = DateTimeOffset.UtcNow;

        _tracker.RecordIdentity(Mac, InternetProtocolVersionEnum.IPv4, null, newer);
        await _flush.FlushAsync();
        _tracker.RecordIdentity(Mac, InternetProtocolVersionEnum.IPv4, null, newer.AddMinutes(-5));

        Assert.Equal(0, await _flush.FlushAsync());
        Assert.Equal(newer, (await ReadAsync(ids[0])).LastSeenUtc);
    }

    /// <summary>
    ///     This test checks that when the tracker refused source addresses because it was full,
    ///     the flush logs one warning with the count.
    /// </summary>
    [Fact]
    public async Task AFlushAfterTheSourceBufferOverflowed_LogsOneWarningWithTheDropCount()
    {
        RecordingLogger logger = new();
        ClientPresenceFlushService flush = new(
            _tracker,
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor<ClientPresenceOptions>(new ClientPresenceOptions()),
            logger
        );
        for (int i = 0; i < ClientPresenceTracker.MaxSourceAddressesPerFlush + 7; i++)
            _tracker.RecordSourceAddress(
                new IPAddress([10, (byte)(i >> 16), (byte)(i >> 8), (byte)i]),
                DateTimeOffset.UtcNow
            );

        await flush.FlushAsync();

        (LogLevel level, string message) = Assert.Single(logger.Messages);
        Assert.Equal(LogLevel.Warning, level);
        Assert.Contains("7 new source addresses", message);
    }

    /// <summary>
    ///     This class keeps every message logged to it, rendered.
    /// </summary>
    private sealed class RecordingLogger : ILogger<ClientPresenceFlushService>
    {
        /// <summary>
        ///     Provides the recorded severity and message pairs for flush assertions.
        /// </summary>
        public List<(LogLevel, string)> Messages { get; } = [];

        /// <summary>
        ///     Returns no logging scope because the fixture only records individual entries.
        /// </summary>
        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => NullLogger.Instance.BeginScope(state);

        /// <summary>Allows every severity to reach the logger fixture.</summary>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>Captures a formatted message and its severity for later assertions.</summary>
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        ) => Messages.Add((logLevel, formatter(state, exception)));
    }

    /// <summary>
    ///     An unknown identifier without a hardware link does not create a device.
    /// </summary>
    [Fact]
    public async Task FlushAsync_ForUnknownIdentityWithoutMac_CreatesNothing()
    {
        Guid[] ids = await SeedDeviceAsync((Mac, InternetProtocolVersionEnum.IPv4));

        _tracker.RecordIdentity(
            "unlinked-identifier",
            InternetProtocolVersionEnum.IPv4,
            null,
            DateTimeOffset.UtcNow
        );

        Assert.Equal(0, await _flush.FlushAsync());
        Assert.Null((await ReadAsync(ids[0])).LastSeenUtc);
    }

    /// <summary>Discovery stores one MAC identity and notifies the client directory about it.</summary>
    [Fact]
    public async Task FlushAsync_ForAnUnknownHardwareSighting_CreatesADiscoveredClient()
    {
        List<Type> signalled = [];
        using IDisposable subscription = _host
            .Services.GetRequiredService<IEntityChangeNotifier>()
            .Subscribe([typeof(DnsClientAddressEntity)], types => signalled.AddRange(types));
        DateTimeOffset seen = DateTimeOffset.UtcNow;
        _tracker.RecordHardwareAddress(
            Convert.FromHexString("AABBCCDDEE01"),
            IPAddress.Parse("192.0.2.10"),
            seen
        );

        await _flush.FlushAsync();

        (IReadOnlyList<DnsClientEntity> clients, IReadOnlyList<DnsClientAddressEntity> addresses) =
            await ReadRegistryAsync();
        DnsClientEntity client = Assert.Single(clients);
        Assert.Equal(DnsClientOriginEnum.Discovered, client.Origin);
        Assert.False(client.IsAcknowledged);
        Assert.Null(client.DisplayName);
        DnsClientAddressEntity entry = Assert.Single(addresses);
        Assert.Equal(client.Id, entry.ClientId);
        Assert.Equal(Mac, entry.ClientIdentifier);
        Assert.Equal(InternetProtocolVersionEnum.IPv4, entry.ProtocolVersion);
        Assert.Equal(seen, entry.FirstSeenUtc);
        Assert.Equal(seen, entry.LastSeenUtc);
        Assert.Equal("192.0.2.10", entry.Address);
        Assert.Contains(typeof(DnsClientAddressEntity), signalled);
    }

    /// <summary>Unknown hardware can be observed without creating a device when discovery is off.</summary>
    [Fact]
    public async Task FlushAsync_WithDiscoveryDisabled_CreatesNothing()
    {
        _options.EnableDeviceDiscovery = false;
        _tracker.RecordHardwareAddress(
            Convert.FromHexString("AABBCCDDEE01"),
            IPAddress.Loopback,
            DateTimeOffset.UtcNow
        );
        await _flush.FlushAsync();
        Assert.Empty((await ReadRegistryAsync()).Clients);
    }

    /// <summary>A DNS query alone cannot create a persistent device.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FlushAsync_ForSourceAddressOnly_CreatesNothing(bool resolved)
    {
        IPAddress address = IPAddress.Parse("192.0.2.10");
        if (resolved)
            _resolver.Map(address, Mac, InternetProtocolVersionEnum.IPv4);
        _tracker.RecordSourceAddress(address, DateTimeOffset.UtcNow);
        await _flush.FlushAsync();
        Assert.Empty((await ReadRegistryAsync()).Clients);
    }

    /// <summary>The registered DUID owns sightings of its embedded MAC.</summary>
    [Fact]
    public async Task FlushAsync_ForKnownDuidHardware_UpdatesExistingDevice()
    {
        Guid[] ids = await SeedDeviceAsync(
            ("00:03:00:01:aa:bb:cc:dd:ee:01", InternetProtocolVersionEnum.IPv6)
        );
        DateTimeOffset seen = DateTimeOffset.UtcNow;
        _tracker.RecordHardwareAddress(
            Convert.FromHexString("AABBCCDDEE01"),
            IPAddress.Parse("2001:db8::10"),
            seen
        );

        Assert.Equal(1, await _flush.FlushAsync());
        Assert.Equal(seen, (await ReadAsync(ids[0])).LastSeenUtc);
        Assert.Single((await ReadRegistryAsync()).Clients);
    }

    /// <summary>An IPv6 address on a MAC identity stays current until IPv4 is observed.</summary>
    [Fact]
    public async Task FlushAsync_ForDiscoveredIpv6Address_RefreshesItUntilIpv4IsSeen()
    {
        byte[] mac = Convert.FromHexString("AABBCCDDEE01");
        DateTimeOffset seen = DateTimeOffset.UtcNow;
        _tracker.RecordHardwareAddress(mac, IPAddress.Parse("2001:db8::10"), seen);
        await _flush.FlushAsync();
        DnsClientAddressEntity entry = Assert.Single((await ReadRegistryAsync()).Addresses);
        Assert.Equal(InternetProtocolVersionEnum.IPv4, entry.ProtocolVersion);
        Assert.Equal("2001:db8::10", entry.Address);

        _tracker.RecordHardwareAddress(mac, IPAddress.Parse("2001:db8::11"), seen.AddSeconds(1));
        await _flush.FlushAsync();
        Assert.Equal("2001:db8::11", (await ReadAsync(entry.Id)).Address);

        _tracker.RecordHardwareAddress(mac, IPAddress.Parse("192.0.2.10"), seen.AddSeconds(2));
        _tracker.RecordHardwareAddress(mac, IPAddress.Parse("2001:db8::12"), seen.AddSeconds(3));
        await _flush.FlushAsync();
        Assert.Equal("192.0.2.10", (await ReadAsync(entry.Id)).Address);

        _tracker.RecordHardwareAddress(mac, IPAddress.Parse("2001:db8::13"), seen.AddSeconds(4));
        await _flush.FlushAsync();
        DnsClientAddressEntity updated = await ReadAsync(entry.Id);
        Assert.Equal("192.0.2.10", updated.Address);
        Assert.Equal(seen.AddSeconds(4), updated.LastSeenUtc);
    }

    /// <summary>Link keys coalesce simultaneous MAC and DHCPv6 identity sightings and allow future sightings to update the row.</summary>
    [Fact]
    public async Task FlushAsync_ForDualStackSightings_CreatesAndUpdatesOneDevice()
    {
        const string duid = "00:03:00:01:aa:bb:cc:dd:ee:01";
        DateTimeOffset seen = DateTimeOffset.UtcNow;
        _tracker.RecordHardwareAddress(
            Convert.FromHexString("AABBCCDDEE01"),
            IPAddress.Parse("192.0.2.10"),
            seen
        );
        _tracker.RecordIdentity(
            duid,
            InternetProtocolVersionEnum.IPv6,
            IPAddress.Parse("2001:db8::10"),
            seen
        );
        await _flush.FlushAsync();
        DnsClientAddressEntity entry = Assert.Single((await ReadRegistryAsync()).Addresses);
        Assert.Equal(Mac, entry.ClientIdentifier);
        Assert.Equal("192.0.2.10", entry.Address);
        _tracker.RecordIdentity(
            duid,
            InternetProtocolVersionEnum.IPv6,
            IPAddress.Parse("2001:db8::10"),
            seen.AddSeconds(1)
        );
        await _flush.FlushAsync();
        Assert.Single((await ReadRegistryAsync()).Clients);
        DnsClientAddressEntity current = Assert.Single((await ReadRegistryAsync()).Addresses);
        Assert.Equal(entry.Id, current.Id);
        Assert.Equal(seen.AddSeconds(1), current.LastSeenUtc);
        Assert.Equal("192.0.2.10", current.Address);
    }

    /// <summary>Many new hardware identities in one flush are bounded by a single creation limit.</summary>
    [Fact]
    public async Task FlushAsync_ForMoreHardwareThanDiscoveryLimit_CreatesOnlyTheLimitAndWarnsOnce()
    {
        RecordingLogger logger = new();
        using ClientPresenceFlushService service = new(
            _tracker,
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor<ClientPresenceOptions>(_options),
            logger
        );
        const int limit = 256;
        for (int i = 0; i < limit + 2; i++)
            _tracker.RecordHardwareAddress(
                [2, 0, 0, 0, (byte)(i >> 8), (byte)i],
                IPAddress.Loopback,
                DateTimeOffset.UtcNow
            );

        await service.FlushAsync();

        (IReadOnlyList<DnsClientEntity> clients, IReadOnlyList<DnsClientAddressEntity> addresses) =
            await ReadRegistryAsync();
        Assert.Equal(limit, clients.Count);
        Assert.Equal(limit, addresses.Count);
        Assert.Single(logger.Messages, message => message.Item1 == LogLevel.Warning);
    }

    /// <summary>New installations discover devices by default.</summary>
    [Fact]
    public void ClientPresenceOptions_Default_EnablesDeviceDiscovery() =>
        Assert.True(new ClientPresenceOptions().EnableDeviceDiscovery);

    private async Task<(
        IReadOnlyList<DnsClientEntity> Clients,
        IReadOnlyList<DnsClientAddressEntity> Addresses
    )> ReadRegistryAsync()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        return (
            await scope.ServiceProvider.GetRequiredService<IDnsClientRepository>().ListAsync(),
            await scope
                .ServiceProvider.GetRequiredService<IDnsClientAddressRepository>()
                .ListAsync()
        );
    }

    /// <summary>
    ///     This test checks that stopping a service whose loop never ran still persists the queued
    ///     sightings. A start with an already-cancelled token is the same state as a host that
    ///     stops before a thread-pool thread picks <c>ExecuteAsync</c> up: the loop never runs, so
    ///     the final flush must come from <c>StopAsync</c>.
    /// </summary>
    [Fact]
    public async Task StopAsync_WhenTheLoopNeverRan_StillPersistsTheQueuedSightings()
    {
        Guid[] ids = await SeedDeviceAsync((Mac, InternetProtocolVersionEnum.IPv4));
        _tracker.RecordIdentity(
            Mac,
            InternetProtocolVersionEnum.IPv4,
            IPAddress.Parse("192.0.2.10"),
            DateTimeOffset.UtcNow
        );

        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        await _flush.StartAsync(cancelled.Token);
        await _flush.StopAsync(CancellationToken.None);

        Assert.NotNull((await ReadAsync(ids[0])).LastSeenUtc);
    }

    /// <summary>
    ///     This test checks that a start followed at once by a stop persists the queued sightings
    ///     whether the loop got to run or not, and that the two final flushes never both claim them.
    /// </summary>
    [Fact]
    public async Task StopAsync_RightAfterStart_PersistsTheQueuedSightings()
    {
        Guid[] ids = await SeedDeviceAsync((Mac, InternetProtocolVersionEnum.IPv4));
        DateTimeOffset seen = DateTimeOffset.UtcNow;
        _tracker.RecordIdentity(Mac, InternetProtocolVersionEnum.IPv4, null, seen);

        await _flush.StartAsync(CancellationToken.None);
        await _flush.StopAsync(CancellationToken.None);

        Assert.Equal(seen, (await ReadAsync(ids[0])).LastSeenUtc);
    }

    /// <summary>
    ///     This test checks that the tracker keeps only the most recent sighting per key, regardless of
    ///     recording order.
    /// </summary>
    [Fact]
    public void TheTrackerCoalescesToTheMostRecentSighting()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _tracker.RecordIdentity(Mac, InternetProtocolVersionEnum.IPv4, null, now);
        _tracker.RecordIdentity(Mac, InternetProtocolVersionEnum.IPv4, null, now.AddMinutes(-1));

        ClientPresenceSnapshot snapshot = _tracker.Drain();

        Assert.Equal(now, Assert.Single(snapshot.Identities).Value.SeenAtUtc);
        Assert.True(_tracker.Drain().IsEmpty);
    }

    /// <summary>
    ///     This test checks that the online window is applied at read time.
    /// </summary>
    [Fact]
    public void OnlineIsInferredFromTheWindow()
    {
        ClientPresenceOptions options = new() { OnlineWindow = TimeSpan.FromMinutes(10) };
        DateTimeOffset now = DateTimeOffset.UtcNow;

        Assert.True(options.IsOnline(now.AddMinutes(-9), now));
        Assert.False(options.IsOnline(now.AddMinutes(-11), now));
        Assert.False(options.IsOnline(null, now));
    }

    /// <summary>
    ///     This class is a fake <see cref="IClientIdentityResolver" /> that resolves addresses from a
    ///     fixed map.
    /// </summary>
    private sealed class FakeResolver : IClientIdentityResolver
    {
        /// <summary>The address-to-identity map.</summary>
        private readonly Dictionary<IPAddress, ClientIdentityResolution> _map = [];

        /// <summary>Adds a mapping.</summary>
        public void Map(
            IPAddress address,
            string identifier,
            InternetProtocolVersionEnum version
        ) => _map[address] = new ClientIdentityResolution(identifier, version);

        /// <inheritdoc />
        public ValueTask<ClientIdentityResolution> ResolveAsync(
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default
        ) => ValueTask.FromResult(_map.GetValueOrDefault(remoteAddress));
    }
}
