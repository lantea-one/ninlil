using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Core.Hygiene;
using Xunit;

// Define our namespace.
namespace Ninlil.Dhcp.Server.DnsIntegration.Tests;

/// <summary>Checks bare-name lookups against the authoritative cache and SQLite scope metadata.</summary>
public sealed partial class DhcpDnsRegistrationServiceTests
{
    /// <summary>A known DHCP name wins even when it has no record of the requested family.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.A, true)]
    [InlineData(DnsResourceRecordTypeEnum.Aaaa, false)]
    public async Task FindAsync_DhcpRegisteredName_PreservesOwnerAndRequestedType(
        DnsResourceRecordTypeEnum type,
        bool hasRecord
    )
    {
        Guid zoneId = await SeedForwardZoneAsync("lan");
        await SeedDhcpScopeAsync("lan pool", zoneId);
        await SeedHostRecordAsync(zoneId, "nas.lan", "192.168.1.20");
        AuthoritativeZoneCache cache = await LoadHostZonesAsync();
        using DhcpRegisteredHostNameSource source = CreateHostNameSource(cache);

        LocalHostNameAnswer result = await FindHostAsync(source, "nas", type);
        Assert.True(result.Exists);
        Assert.Equal(DnsAnswerSourceEnum.Authoritative, result.AnswerSource);
        if (!hasRecord)
        {
            Assert.Empty(result.Records);
            return;
        }

        DnsResourceRecord record = Assert.Single(result.Records);
        Assert.Equal(DnsName.Parse("nas"), record.Name);
        Assert.Equal(DnsResourceRecordTypeEnum.A, record.Type);
        Assert.Equal(300u, record.TimeToLive);
        Assert.Equal(IPAddress.Parse("192.168.1.20").GetAddressBytes(), record.Data);
    }

    /// <summary>Static data is left to the local-domain source.</summary>
    [Fact]
    public async Task FindAsync_StaticName_AllowsAnotherSourceToAnswer()
    {
        Guid zoneId = await SeedForwardZoneAsync("lan");
        await SeedDhcpScopeAsync("lan pool", zoneId);
        await SeedHostRecordAsync(zoneId, "printer.lan", "192.168.1.20", dhcp: false);
        AuthoritativeZoneCache cache = await LoadHostZonesAsync();
        using DhcpRegisteredHostNameSource source = CreateHostNameSource(cache);

        Assert.False((await FindHostAsync(source, "printer")).Exists);
        Assert.Equal(LocalHostNameSourceOrder.DhcpRegisteredNames, source.Order);
    }

    /// <summary>IPv6 scope ranges include both endpoints. Other clients get the first zone by name.</summary>
    [Theory]
    [InlineData("fd00:2::10", "fd00:2::15")]
    [InlineData("fd00:2::20", "fd00:2::15")]
    [InlineData("fd00:2::21", "fd00:1::15")]
    public async Task FindAsync_DuplicateNames_PrefersMatchingScopeBeforeZoneName(
        string client,
        string expected
    )
    {
        Guid b = await SeedForwardZoneAsync("b.lan");
        Guid a = await SeedForwardZoneAsync("a.lan");
        await SeedHostRecordAsync(b, "nas.b.lan", "fd00:2::15");
        await SeedHostRecordAsync(a, "nas.a.lan", "fd00:1::15");
        await SeedV6ScopeAsync(b, "b pool", "fd00:2::");
        await SeedV6ScopeAsync(a, "a pool", "fd00:1::");
        AuthoritativeZoneCache cache = await LoadHostZonesAsync();
        using DhcpRegisteredHostNameSource source = CreateHostNameSource(cache);

        LocalHostNameAnswer result = await FindHostAsync(
            source,
            "nas",
            DnsResourceRecordTypeEnum.Aaaa,
            client
        );
        Assert.True(result.Exists);
        DnsResourceRecord record = Assert.Single(result.Records);
        Assert.Equal(DnsResourceRecordTypeEnum.Aaaa, record.Type);
        Assert.Equal(IPAddress.Parse(expected).GetAddressBytes(), record.Data);
    }

    /// <summary>Lease cleanup only needs to reload the affected authoritative zone.</summary>
    [Fact]
    public async Task FindAsync_CachedZoneReloadsAfterRecordRemoval_StopsAnswering()
    {
        Guid zoneId = await SeedForwardZoneAsync("lan");
        await SeedDhcpScopeAsync("lan pool", zoneId);
        RecordEntity record = await SeedHostRecordAsync(zoneId, "nas.lan", "192.168.1.20");
        AuthoritativeZoneCache cache = await LoadHostZonesAsync();
        using DhcpRegisteredHostNameSource source = CreateHostNameSource(cache);
        Assert.True((await FindHostAsync(source, "nas")).Exists);

        _recordRepository.Remove(record);
        await _unitOfWork.SaveChangesAsync();
        await cache.ReloadZoneAsync(zoneId);

        Assert.False((await FindHostAsync(source, "nas")).Exists);
    }

    /// <summary>Scope edits become visible through the change notifier within the snapshot lifetime.</summary>
    [Fact]
    public async Task FindAsync_ScopeMovesToAnotherZone_UsesNewZoneOnNextLookup()
    {
        Guid a = await SeedForwardZoneAsync("a.lan");
        Guid b = await SeedForwardZoneAsync("b.lan");
        await SeedHostRecordAsync(a, "nas.a.lan", "192.168.1.20");
        await SeedHostRecordAsync(b, "nas.b.lan", "192.168.2.20");
        DhcpScopeEntity scope = await SeedDhcpScopeAsync("pool", a);
        AuthoritativeZoneCache cache = await LoadHostZonesAsync();
        using DhcpRegisteredHostNameSource source = CreateHostNameSource(cache);
        Assert.Equal(
            IPAddress.Parse("192.168.1.20").GetAddressBytes(),
            Assert.Single((await FindHostAsync(source, "nas")).Records).Data
        );

        scope.DnsZoneId = b;
        _scopeRepository.Update(scope);
        await _unitOfWork.SaveChangesAsync();

        Assert.Equal(
            IPAddress.Parse("192.168.2.20").GetAddressBytes(),
            Assert.Single((await FindHostAsync(source, "nas")).Records).Data
        );
    }

    /// <summary>Database changes from outside the process use the 60-second refresh path.</summary>
    [Fact]
    public async Task FindAsync_ScopeAddedWithoutNotification_RefreshesAfterSixtySeconds()
    {
        Guid zoneId = await SeedForwardZoneAsync("lan");
        await SeedHostRecordAsync(zoneId, "nas.lan", "192.168.1.20");
        AuthoritativeZoneCache cache = await LoadHostZonesAsync();
        ManualTimeProvider clock = new();
        using DhcpRegisteredHostNameSource source = CreateHostNameSource(
            cache,
            new EntityChangeNotifier(),
            clock
        );
        Assert.False((await FindHostAsync(source, "nas")).Exists);
        await SeedDhcpScopeAsync("lan pool", zoneId);
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False((await FindHostAsync(source, "nas")).Exists);

        clock.Advance(TimeSpan.FromSeconds(1));
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!(await FindHostAsync(source, "nas")).Exists)
            await Task.Delay(10, timeout.Token);
    }

    private DhcpRegisteredHostNameSource CreateHostNameSource(
        AuthoritativeZoneCache cache,
        IEntityChangeNotifier notifier = null,
        TimeProvider clock = null
    ) =>
        new(
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            cache,
            notifier ?? _host.Services.GetRequiredService<IEntityChangeNotifier>(),
            NullLogger<DhcpRegisteredHostNameSource>.Instance,
            clock
        );

    private static ValueTask<LocalHostNameAnswer> FindHostAsync(
        DhcpRegisteredHostNameSource source,
        string name,
        DnsResourceRecordTypeEnum type = DnsResourceRecordTypeEnum.A,
        string client = "192.168.1.15"
    ) => source.FindAsync(DnsName.Parse(name), type, IPAddress.Parse(client), default);

    private async Task<AuthoritativeZoneCache> LoadHostZonesAsync()
    {
        AuthoritativeZoneCache cache = new(
            _host.Services.GetRequiredService<IServiceScopeFactory>()
        );
        await cache.StartAsync(default);
        return cache;
    }

    private async Task<RecordEntity> SeedHostRecordAsync(
        Guid zoneId,
        string name,
        string addressText,
        bool dhcp = true
    )
    {
        IPAddress address = IPAddress.Parse(addressText);
        bool ipv4 = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;
        IDnsRecordData data = ipv4 ? new ARecordData(address) : new AaaaRecordData(address);
        RecordEntity record = new()
        {
            Id = Guid.NewGuid(),
            ZoneId = zoneId,
            Name = name,
            Type = ipv4 ? DnsResourceRecordTypeEnum.A : DnsResourceRecordTypeEnum.Aaaa,
            DataJson = Ninlil.Common.Serializer.JsonSerializer.Serialize(data.GetType(), data),
            TimeToLiveSeconds = 300,
            ManagedByFeature = dhcp ? RecordManagedByFeatureEnum.Dhcp : null,
        };
        await _recordRepository.AddAsync(record);
        await _unitOfWork.SaveChangesAsync();
        return record;
    }

    private async Task SeedV6ScopeAsync(Guid zoneId, string name, string rangePrefix)
    {
        await _scopeRepository.AddAsync(
            new DhcpScopeEntity
            {
                Id = Guid.NewGuid(),
                Name = name,
                DnsZoneId = zoneId,
                ProtocolVersion = InternetProtocolVersionEnum.IPv6,
                RangeStartAddress = rangePrefix + "10",
                RangeEndAddress = rangePrefix + "20",
                SubnetPrefixLength = 64,
            }
        );
        await _unitOfWork.SaveChangesAsync();
    }
}
