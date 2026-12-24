using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Dns.Server.Authoritative.Options;
using Ninlil.Dns.Server.Authoritative.Scavenging;
using Ninlil.Dns.Server.Authoritative.Tests.Fakes;
using Ninlil.Dns.Server.Core.Events;
using Xunit;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Update;

/// <summary>Checks record aging with the update resolver, SQLite, a manual clock and a recording event publisher.</summary>
public sealed partial class CloudPrimaryDynamicUpdateTests
{
    /// <summary>Deleting a public RRset leaves a same-owner private address in place.</summary>
    [Fact]
    public async Task Update_AnswerPolicyAtTheSameOwner_PreservesThePrivateRow()
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RecordEntity row = RecordEntityCodec.FromWireRecord(
            ARecord(ClaimedName, 7),
            _zoneIds[SecureZone]
        );
        row.ClientGroupId = Guid.NewGuid();
        await scope.ServiceProvider.GetRequiredService<IRecordRepository>().AddAsync(row);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await UpdateAsync(SecureZone, UpdateKey, ARecord(ClaimedName, 8))
        );
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await UpdateAsync(
                SecureZone,
                UpdateKey,
                DeleteRrset(ClaimedName, DnsResourceRecordTypeEnum.A)
            )
        );
        Assert.Equal(row.Id, (await AgingRecordAsync()).Id);
    }

    private readonly ManualTimeProvider _agingClock = new();
    private readonly RecordingEventPublisher _agingEvents = new();

    /// <summary>Repeated adds outside the no-refresh interval update only the stored refresh time.</summary>
    [Fact]
    public async Task UpdateAging_IdenticalAddAcrossTheNoRefreshInterval_OnlyRefreshesTheTimestamp()
    {
        DateTimeOffset first = _agingClock.GetUtcNow();
        DnsResourceRecord add = ARecord(ClaimedName, 1);
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, add));
        RecordEntity created = await AgingRecordAsync();
        Assert.Equal(first, created.DynamicRefreshedUtc);
        uint serial = await SerialOfAsync(SecureZone);

        _agingClock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, add));
        Assert.Equal(first, (await AgingRecordAsync()).DynamicRefreshedUtc);

        _agingClock.Advance(TimeSpan.FromDays(7));
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, add));
        RecordEntity refreshed = await AgingRecordAsync();
        Assert.Equal(_agingClock.GetUtcNow(), refreshed.DynamicRefreshedUtc);
        Assert.Equal(created.Id, refreshed.Id);
        Assert.Equal(serial, await SerialOfAsync(SecureZone));
        Assert.Single(_agingEvents.Published.OfType<DnsZoneChangedEvent>());
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        Assert.Single(
            await scope
                .ServiceProvider.GetRequiredService<IZoneChangeJournalRepository>()
                .ListSinceSerialAsync(_zoneIds[SecureZone], 0)
        );
    }

    /// <summary>Scavenging removes only expired records and releases a claim only after the name becomes empty.</summary>
    [Fact]
    public async Task ScavengeAging_ExpiredRecordsAcrossTwoBatches_ProtectsStaticRecordsAndRemainingClaims()
    {
        Guid staticId = await StoreAgingRecordAsync(SecureZone, ARecord(OtherHost, 10));
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await GssAsync(Alice, ARecord(ClaimedName, 1), PtrRecord(ClaimedName))
        );
        _agingClock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Bob, ARecord(OtherHost, 2)));
        uint before = await SerialOfAsync(SecureZone);
        int events = _agingEvents.Published.OfType<DnsZoneChangedEvent>().Count();

        // A record exactly at the end of both seven-day intervals is still current.
        _agingClock.Advance(TimeSpan.FromDays(14) - TimeSpan.FromHours(1));
        Assert.Equal(0, await ScavengeAsync(SecureZone, 2));
        Assert.Equal(before, await SerialOfAsync(SecureZone));
        _agingClock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(2, await ScavengeAsync(SecureZone, 2));
        Assert.Equal(before + 1, await SerialOfAsync(SecureZone));
        Assert.Null(await OwnerAsync(ClaimedName));
        Assert.Equal(Bob, await OwnerAsync(OtherHost));
        Assert.Equal(2, (await RecordsOfAsync(SecureZone)).Count(row => row.Name == OtherHost));
        Assert.Equal(1, await ScavengeAsync(SecureZone, 2));
        Assert.Equal(0, await ScavengeAsync(SecureZone, 2));
        Assert.Equal(before + 2, await SerialOfAsync(SecureZone));
        Assert.Equal(events + 2, _agingEvents.Published.OfType<DnsZoneChangedEvent>().Count());
        Assert.Equal(Bob, await OwnerAsync(OtherHost));
        RecordEntity remaining = Assert.Single(
            await RecordsOfAsync(SecureZone),
            row => row.Name == OtherHost
        );
        Assert.Equal(staticId, remaining.Id);
        Assert.Null(remaining.DynamicRefreshedUtc);
        Assert.DoesNotContain(await RecordsOfAsync(SecureZone), row => row.Name == ClaimedName);
    }

    /// <summary>An identical dynamic update cannot opt an operator or feature-managed record into scavenging.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(RecordManagedByFeatureEnum.Ptr)]
    public async Task UpdateAging_IdenticalAddToAStaticOrManagedRecord_LeavesItStatic(
        RecordManagedByFeatureEnum? feature
    )
    {
        DnsResourceRecord add = ARecord(ClaimedName, 8);
        Guid id = await StoreAgingRecordAsync(SecureZone, add, feature);
        uint before = await SerialOfAsync(SecureZone);
        Assert.Equal(DnsResponseCodeEnum.NoError, await UpdateAsync(SecureZone, UpdateKey, add));
        _agingClock.Advance(TimeSpan.FromDays(15));
        Assert.Equal(0, await ScavengeAsync(SecureZone, 8));
        RecordEntity remaining = await AgingRecordAsync();
        Assert.Equal(id, remaining.Id);
        Assert.Equal(feature, remaining.ManagedByFeature);
        Assert.Null(remaining.DynamicRefreshedUtc);
        Assert.Equal(before, await SerialOfAsync(SecureZone));
    }

    /// <summary>Disabling aging protects a record even when its timestamp predates the scavenging cutoff.</summary>
    [Fact]
    public async Task ScavengeAging_DisabledZone_LeavesExpiredDataUntouched()
    {
        Guid id = await StoreAgingRecordAsync(
            PrimaryZone,
            ARecord($"client.{PrimaryZone}", 3),
            refreshed: _agingClock.GetUtcNow() - TimeSpan.FromDays(21)
        );
        Assert.Equal(0, await ScavengeAsync(PrimaryZone, 8));
        Assert.Contains(await RecordsOfAsync(PrimaryZone), row => row.Id == id);
        Assert.Equal(100u, await SerialOfAsync(PrimaryZone));
        Assert.Empty(_agingEvents.Published.OfType<DnsZoneChangedEvent>());
    }

    /// <summary>The scheduled pass sweeps eligible zones and leaves otherwise identical disabled zones alone.</summary>
    [Fact]
    public async Task ScavengeAging_ScheduledPass_UsesTheCurrentZonePolicy()
    {
        Assert.Equal(DnsResponseCodeEnum.NoError, await GssAsync(Alice, ARecord(ClaimedName, 1)));
        string disabled = $"client.{PrimaryZone}";
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await UpdateAsync(PrimaryZone, UpdateKey, ARecord(disabled, 2))
        );
        _agingClock.Advance(TimeSpan.FromDays(15));
        DnsScavengingService service = new(
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            Microsoft.Extensions.Options.Options.Create(new DnsScavengingOptions()),
            _agingClock,
            NullLogger<DnsScavengingService>.Instance
        );
        using (service)
        {
            await service.RunPassAsync(default);
            Assert.Null(await service.ScavengeZoneAsync(Guid.NewGuid()));
        }
        Assert.Null(await OwnerAsync(ClaimedName));
        Assert.DoesNotContain(await RecordsOfAsync(SecureZone), row => row.Name == ClaimedName);
        Assert.Contains(
            await RecordsOfAsync(PrimaryZone),
            row => row.Name == disabled && row.DynamicRefreshedUtc != null
        );
    }

    /// <summary>Clients can replace an entire RRset with the original data in a single UPDATE.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateAging_DeleteAndReAddSameRecord_PreservesAgeAndIdentity(bool managed)
    {
        DnsResourceRecord add = ARecord(ClaimedName, 1);
        if (managed)
            await StoreAgingRecordAsync(SecureZone, add, RecordManagedByFeatureEnum.Dhcp);
        else
            Assert.Equal(
                DnsResponseCodeEnum.NoError,
                await UpdateAsync(SecureZone, UpdateKey, add)
            );

        RecordEntity original = await AgingRecordAsync();
        uint serial = await SerialOfAsync(SecureZone);
        _agingClock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await UpdateAsync(
                SecureZone,
                UpdateKey,
                DeleteRrset(ClaimedName, DnsResourceRecordTypeEnum.A),
                add
            )
        );
        RecordEntity registered = await AgingRecordAsync();
        Assert.Equal(original.Id, registered.Id);
        Assert.Equal(original.ManagedByFeature, registered.ManagedByFeature);
        Assert.Equal(original.DynamicRefreshedUtc, registered.DynamicRefreshedUtc);
        Assert.Equal(serial, await SerialOfAsync(SecureZone));
    }

    /// <summary>The apex NS set is zone infrastructure. A delegated name's NS can still expire.</summary>
    [Fact]
    public async Task ScavengeAging_RegisteredNameServers_RetainsTheApex()
    {
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await UpdateAsync(
                SecureZone,
                UpdateKey,
                NsRecord(SecureZone, "ns.example."),
                NsRecord(OtherHost, "delegation.example.")
            )
        );
        _agingClock.Advance(TimeSpan.FromDays(15));
        Assert.Equal(1, await ScavengeAsync(SecureZone, 8));
        IReadOnlyList<RecordEntity> records = await RecordsOfAsync(SecureZone);
        Assert.Contains(
            records,
            row =>
                row.Type == DnsResourceRecordTypeEnum.NS
                && row.Name == SecureZone
                && row.DynamicRefreshedUtc is null
        );
        Assert.DoesNotContain(records, row => row.Name == OtherHost);
    }

    /// <summary>A restored timestamp cannot cause the final apex NS to expire.</summary>
    [Fact]
    public async Task ScavengeAging_RestoredApexNameServer_ClearsOnlyItsTimestamp()
    {
        Guid id = await StoreAgingRecordAsync(
            SecureZone,
            NsRecord(SecureZone, "restore.example."),
            refreshed: _agingClock.GetUtcNow().AddDays(-15)
        );
        uint before = await SerialOfAsync(SecureZone);
        Assert.Equal(0, await ScavengeAsync(SecureZone, 1));
        Assert.Equal(before, await SerialOfAsync(SecureZone));
        Assert.Null(
            Assert
                .Single(await RecordsOfAsync(SecureZone), record => record.Id == id)
                .DynamicRefreshedUtc
        );
    }

    /// <summary>A restored apex NS uses a batch slot without contributing to the deletion count.</summary>
    [Fact]
    public async Task ScavengeAging_FullBatchIncludesRestoredApex_ContinuesToTheNextBatch()
    {
        DateTimeOffset now = _agingClock.GetUtcNow();
        await StoreAgingRecordAsync(
            SecureZone,
            NsRecord(SecureZone, "restored.example."),
            refreshed: now.AddDays(-20)
        );
        await using (AsyncServiceScope scope = _host.Services.CreateAsyncScope())
        {
            IRecordRepository records =
                scope.ServiceProvider.GetRequiredService<IRecordRepository>();
            for (byte index = 1; index <= 100; index++)
            {
                RecordEntity record = RecordEntityCodec.FromWireRecord(
                    ARecord(ClaimedName, index),
                    _zoneIds[SecureZone]
                );
                record.DynamicRefreshedUtc = now.AddDays(-15);
                await records.AddAsync(record);
            }
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        uint serial = await SerialOfAsync(SecureZone);
        using DnsScavengingService service = new(
            _host.Services.GetRequiredService<IServiceScopeFactory>(),
            Microsoft.Extensions.Options.Options.Create(new DnsScavengingOptions()),
            _agingClock,
            NullLogger<DnsScavengingService>.Instance
        );
        Assert.Equal(100, await service.ScavengeZoneAsync(_zoneIds[SecureZone]));
        Assert.Equal(serial + 2, await SerialOfAsync(SecureZone));
        Assert.DoesNotContain(await RecordsOfAsync(SecureZone), row => row.Name == ClaimedName);
    }

    private async Task<int?> ScavengeAsync(string zoneName, int max)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        var batch = await scope
            .ServiceProvider.GetRequiredService<IZoneUpdateService>()
            .ScavengeBatchAsync(_zoneIds[zoneName], max);
        return batch?.Deleted;
    }

    private async Task<Guid> StoreAgingRecordAsync(
        string zoneName,
        DnsResourceRecord wire,
        RecordManagedByFeatureEnum? feature = null,
        DateTimeOffset? refreshed = null
    )
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        RecordEntity record = RecordEntityCodec.FromWireRecord(wire, _zoneIds[zoneName]);
        record.ManagedByFeature = feature;
        record.DynamicRefreshedUtc = refreshed;
        await scope.ServiceProvider.GetRequiredService<IRecordRepository>().AddAsync(record);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return record.Id;
    }

    private async Task<RecordEntity> AgingRecordAsync() =>
        Assert.Single(await RecordsOfAsync(SecureZone), record => record.Name == ClaimedName);
}
