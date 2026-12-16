using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>
///     Verifies the aging migration on empty databases and when a zone and record already exist.
/// </summary>
public abstract class RecordAgingMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>
    ///     Migration gives zones seven-day intervals with aging disabled and leaves existing
    ///     records static.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Migrate_WithOrWithoutAnExistingZone_AppliesAgingDefaults(bool seedZone)
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        List<string> migrations = [.. context.Database.GetMigrations()];
        int index = migrations.FindIndex(name =>
            name.EndsWith("_AddRecordAging", StringComparison.Ordinal)
        );
        Assert.True(index > 0, "The record aging migration is missing.");

        Guid zoneId = Guid.NewGuid();
        Guid recordId = Guid.NewGuid();
        const string zoneName = "existing.example";
        const string recordName = "host.existing.example";
        if (seedZone)
        {
            await context.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            await LegacyZoneSeed.InsertAsync(context, fixture.Engine, zoneId, zoneName);
            await LegacyRecordSeed.InsertAsync(
                context,
                fixture.Engine,
                zoneId,
                recordId,
                recordName,
                "{}",
                timeToLiveSeconds: 60
            );
        }

        await context.Database.MigrateAsync();

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IZoneRepository zones = scope.ServiceProvider.GetRequiredService<IZoneRepository>();
        IRecordRepository records = scope.ServiceProvider.GetRequiredService<IRecordRepository>();
        if (!seedZone)
        {
            await zones.AddAsync(
                new ZoneEntity
                {
                    Id = zoneId,
                    Name = zoneName,
                    Type = ZoneTypeEnum.Primary,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );
            await records.AddAsync(
                new RecordEntity
                {
                    Id = recordId,
                    ZoneId = zoneId,
                    Name = recordName,
                    Type = DnsResourceRecordTypeEnum.A,
                    TimeToLiveSeconds = 60,
                    DataJson = "{}",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        ZoneEntity zone = await zones.GetByIdAsync(zoneId);
        RecordEntity record = await records.GetByIdAsync(recordId);
        Assert.NotNull(zone);
        Assert.NotNull(record);
        Assert.False(zone.AgingEnabled);
        Assert.Equal(TimeSpan.FromDays(7), zone.AgingNoRefreshInterval);
        Assert.Equal(TimeSpan.FromDays(7), zone.AgingRefreshInterval);
        Assert.Equal(recordName, record.Name);
        Assert.Null(record.DynamicRefreshedUtc);
    }
}

/// <summary>
///     Runs <see cref="RecordAgingMigrationTestsBase" /> against SQLite.
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteRecordAgingMigrationTests(SqliteEngineFixture fixture)
    : RecordAgingMigrationTestsBase(fixture);

/// <summary>
///     Runs <see cref="RecordAgingMigrationTestsBase" /> against PostgreSQL.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlRecordAgingMigrationTests(PostgreSqlEngineFixture fixture)
    : RecordAgingMigrationTestsBase(fixture);

/// <summary>
///     Runs <see cref="RecordAgingMigrationTestsBase" /> against MySQL.
/// </summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlRecordAgingMigrationTests(MySqlEngineFixture fixture)
    : RecordAgingMigrationTestsBase(fixture);

/// <summary>
///     Runs <see cref="RecordAgingMigrationTestsBase" /> against SQL Server.
/// </summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerRecordAgingMigrationTests(SqlServerEngineFixture fixture)
    : RecordAgingMigrationTestsBase(fixture);
