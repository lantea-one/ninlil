using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>
///     Verifies aging settings and the database-side scavenging query on each storage engine.
/// </summary>
public abstract class RecordAgingRepositoryTestsBase(EngineFixtureBase fixture)
{
    private static readonly DateTimeOffset cutoff = new(2026, 10, 15, 10, 5, 30, TimeSpan.Zero);

    /// <summary>
    ///     New zones and static records carry the defaults after a round trip through storage.
    /// </summary>
    [Fact]
    public async Task SaveChangesAsync_NewZoneAndRecord_LoadWithAgingDisabledAndNoTimestamp()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        ZoneEntity zone = NewZone("example.test");
        RecordEntity record = NewRecord(zone.Id, "static.example.test");
        await SeedAsync(database, [zone], [record]);

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        ZoneEntity savedZone = await scope
            .ServiceProvider.GetRequiredService<IZoneRepository>()
            .GetByIdAsync(zone.Id);
        RecordEntity savedRecord = await scope
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .GetByIdAsync(record.Id);

        Assert.False(savedZone.AgingEnabled);
        Assert.Equal(TimeSpan.FromDays(7), savedZone.AgingNoRefreshInterval);
        Assert.Equal(TimeSpan.FromDays(7), savedZone.AgingRefreshInterval);
        Assert.Null(savedRecord.DynamicRefreshedUtc);
    }

    /// <summary>
    ///     Enabled aging persists both a zero interval and a non-default interval over one day.
    /// </summary>
    [Fact]
    public async Task SaveChangesAsync_CustomAgingSettings_PreserveTheZeroInterval()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        ZoneEntity zone = NewZone("example.test");
        zone.AgingEnabled = true;
        zone.AgingNoRefreshInterval = TimeSpan.Zero;
        zone.AgingRefreshInterval = TimeSpan.FromDays(11) + TimeSpan.FromTicks(13);
        await SeedAsync(database, [zone], []);

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        ZoneEntity saved = await scope
            .ServiceProvider.GetRequiredService<IZoneRepository>()
            .GetByIdAsync(zone.Id);

        Assert.True(saved.AgingEnabled);
        Assert.Equal(TimeSpan.Zero, saved.AgingNoRefreshInterval);
        Assert.Equal(zone.AgingRefreshInterval, saved.AgingRefreshInterval);
    }

    /// <summary>
    ///     A batch contains only records in its zone strictly older than the cutoff. Adjacent
    ///     instants and different offsets expose timestamp truncation or comparison by local time.
    /// </summary>
    [Fact]
    public async Task ListScavengeableAsync_MixedRecords_ReturnsOldestDynamicRecordsWithinTheLimit()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        ZoneEntity zone = NewZone("example.test");
        ZoneEntity otherZone = NewZone("other.test");
        // Exempt rows must not consume a slot ahead of a scavengeable record.
        RecordEntity managed = NewRecord(zone.Id, "managed.example.test", cutoff.AddDays(-1));
        managed.ManagedByFeature = RecordManagedByFeatureEnum.Dhcp;
        RecordEntity soa = NewRecord(zone.Id, "example.test", cutoff.AddDays(-1));
        soa.Type = DnsResourceRecordTypeEnum.Soa;
        RecordEntity older = NewRecord(zone.Id, "older.example.test", cutoff.AddHours(-1));
        RecordEntity adjacent = NewRecord(
            zone.Id,
            "adjacent.example.test",
            cutoff.AddTicks(-1).ToOffset(TimeSpan.FromHours(2))
        );
        await SeedAsync(
            database,
            [zone, otherZone],
            [
                managed,
                soa,
                adjacent,
                NewRecord(zone.Id, "static.example.test"),
                NewRecord(zone.Id, "newer.example.test", cutoff.AddTicks(1)),
                older,
                NewRecord(zone.Id, "equal.example.test", cutoff.ToOffset(TimeSpan.FromHours(-4))),
                NewRecord(otherZone.Id, "older.other.test", cutoff.AddHours(-2)),
            ]
        );

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IRecordRepository records = scope.ServiceProvider.GetRequiredService<IRecordRepository>();

        IReadOnlyList<RecordEntity> limited = await records.ListScavengeableAsync(
            zone.Id,
            cutoff,
            max: 1
        );
        Assert.Equal(older.Id, Assert.Single(limited).Id);

        IReadOnlyList<RecordEntity> batch = await records.ListScavengeableAsync(
            zone.Id,
            cutoff.ToOffset(TimeSpan.FromHours(4)),
            max: 10
        );
        Assert.Equal([older.Id, adjacent.Id], batch.Select(record => record.Id));
        Assert.Equal(cutoff.AddTicks(-1), batch[1].DynamicRefreshedUtc);
        Assert.Equal(TimeSpan.Zero, batch[1].DynamicRefreshedUtc.Value.Offset);
    }

    /// <summary>
    ///     A nonpositive maximum is rejected, since some providers treat zero as unlimited.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ListScavengeableAsync_NonpositiveLimit_RejectsTheBatch(int max)
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IRecordRepository records = scope.ServiceProvider.GetRequiredService<IRecordRepository>();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            records.ListScavengeableAsync(Guid.NewGuid(), cutoff, max)
        );
    }

    private static ZoneEntity NewZone(string name) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Type = ZoneTypeEnum.Primary,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

    private static RecordEntity NewRecord(
        Guid zoneId,
        string name,
        DateTimeOffset? refresh = null
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            ZoneId = zoneId,
            Name = name,
            Type = DnsResourceRecordTypeEnum.A,
            TimeToLiveSeconds = 60,
            DataJson = "{}",
            DynamicRefreshedUtc = refresh,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

    private static async Task SeedAsync(
        EngineDatabase database,
        ZoneEntity[] zones,
        RecordEntity[] records
    )
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IZoneRepository>().AddRangeAsync(zones);
        await scope.ServiceProvider.GetRequiredService<IRecordRepository>().AddRangeAsync(records);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }
}

/// <summary>
///     Runs <see cref="RecordAgingRepositoryTestsBase" /> against SQLite.
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteRecordAgingRepositoryTests(SqliteEngineFixture fixture)
    : RecordAgingRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="RecordAgingRepositoryTestsBase" /> against PostgreSQL.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlRecordAgingRepositoryTests(PostgreSqlEngineFixture fixture)
    : RecordAgingRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="RecordAgingRepositoryTestsBase" /> against MySQL.
/// </summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlRecordAgingRepositoryTests(MySqlEngineFixture fixture)
    : RecordAgingRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="RecordAgingRepositoryTestsBase" /> against SQL Server.
/// </summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerRecordAgingRepositoryTests(SqlServerEngineFixture fixture)
    : RecordAgingRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="RecordAgingRepositoryTestsBase" /> against MongoDB on a replica set.
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbRecordAgingRepositoryTests(MongoDbEngineFixture fixture)
    : RecordAgingRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="RecordAgingRepositoryTestsBase" /> against standalone MongoDB.
/// </summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneRecordAgingRepositoryTests(
    MongoDbStandaloneEngineFixture fixture
) : RecordAgingRepositoryTestsBase(fixture);
