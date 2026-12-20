using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>Exercises discovery migrations on fresh relational databases and databases with known clients.</summary>
public abstract class DiscoveredClientMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>An upgrade acknowledges old rows and allows new unacknowledged discoveries.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Migrate_WithOrWithoutAKnownClient_AcknowledgesOnlyExistingRows(
        bool seedClient
    )
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        string[] migrations = [.. context.Database.GetMigrations()];
        int index = Array.FindIndex(
            migrations,
            name => name.EndsWith("_AddDiscoveredClients", StringComparison.Ordinal)
        );
        Assert.True(index > 0, "The discovered client migration is missing.");

        Guid knownId = Guid.NewGuid();
        if (seedClient)
        {
            await context.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
            StorageEngineEnum engine = fixture.Engine;
            string table = LegacyZoneSeed.Quote(engine, "NinlilDnsClients");
            string columns = string.Join(
                ", ",
                new[] { "Id", "Origin", "CreatedAtUtc", "IsDisabled", "IsFavorite" }.Select(name =>
                    LegacyZoneSeed.Quote(engine, name)
                )
            );
            string sql =
                $"INSERT INTO {table} ({columns}) VALUES ({{0}}, 'Dhcp', {{1}}, {{2}}, {{2}})";
            await context.Database.ExecuteSqlRawAsync(
                sql,
                knownId,
                DateTimeOffset.UtcNow.UtcTicks,
                false
            );
        }

        await context.Database.MigrateAsync();
        if (seedClient)
        {
            DnsClientEntity known = await context
                .Set<DnsClientEntity>()
                .SingleAsync(client => client.Id == knownId);
            Assert.True(known.IsAcknowledged);
            Assert.Equal(DnsClientOriginEnum.Dhcp, known.Origin);
        }

        DnsClientEntity discovered = new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Origin = DnsClientOriginEnum.Discovered,
        };
        context.Set<DnsClientEntity>().Add(discovered);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        DnsClientEntity stored = await context
            .Set<DnsClientEntity>()
            .SingleAsync(client => client.Id == discovered.Id);
        Assert.False(stored.IsAcknowledged);
        Assert.Equal(DnsClientOriginEnum.Discovered, stored.Origin);

        // An explicit rollback preserves the device under an origin distinguishable by older builds.
        await context.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);
        await context.Database.MigrateAsync();
        context.ChangeTracker.Clear();
        DnsClientEntity restored = await context
            .Set<DnsClientEntity>()
            .SingleAsync(client => client.Id == discovered.Id);
        Assert.Equal(DnsClientOriginEnum.Manual, restored.Origin);
        Assert.True(restored.IsAcknowledged);
    }
}

/// <summary>
///     Runs <see cref="DiscoveredClientMigrationTestsBase" /> against SQLite.
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteDiscoveredClientMigrationTests(SqliteEngineFixture fixture)
    : DiscoveredClientMigrationTestsBase(fixture);

/// <summary>
///     Runs <see cref="DiscoveredClientMigrationTestsBase" /> against PostgreSQL.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlDiscoveredClientMigrationTests(PostgreSqlEngineFixture fixture)
    : DiscoveredClientMigrationTestsBase(fixture);

/// <summary>
///     Runs <see cref="DiscoveredClientMigrationTestsBase" /> against MySQL.
/// </summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlDiscoveredClientMigrationTests(MySqlEngineFixture fixture)
    : DiscoveredClientMigrationTestsBase(fixture);

/// <summary>
///     Runs <see cref="DiscoveredClientMigrationTestsBase" /> against SQL Server.
/// </summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerDiscoveredClientMigrationTests(SqlServerEngineFixture fixture)
    : DiscoveredClientMigrationTestsBase(fixture);
