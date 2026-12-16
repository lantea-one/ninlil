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
///     Verifies the secure update migration against both empty databases and databases with
///     an existing TSIG-enabled zone.
/// </summary>
public abstract class SecureDynamicUpdateMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>
    ///     Secure-update settings default to disabled on upgrade and keep the zone's TSIG settings.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Migrate_WithOrWithoutAnExistingZone_AppliesSecureUpdateSchema(bool seedZone)
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();

        List<string> migrations = [.. context.Database.GetMigrations()];
        int index = migrations.FindIndex(name =>
            name.EndsWith("_AddSecureDynamicUpdate", StringComparison.Ordinal)
        );
        Assert.True(index > 0, "The secure dynamic update migration is missing.");

        if (seedZone)
        {
            await context.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);

            await LegacyZoneSeed.InsertAsync(
                context,
                fixture.Engine,
                Guid.NewGuid(),
                "existing.example",
                "existing-key"
            );
        }

        await context.Database.MigrateAsync();

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IZoneRepository zones = scope.ServiceProvider.GetRequiredService<IZoneRepository>();
        if (!seedZone)
        {
            await zones.AddAsync(
                new ZoneEntity
                {
                    Id = Guid.NewGuid(),
                    Name = "existing.example",
                    Type = ZoneTypeEnum.Primary,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        ZoneEntity zone = await zones.FindByNameAsync("existing.example");
        Assert.NotNull(zone);
        Assert.False(zone.GssUpdateEnabled);
        Assert.Empty(zone.GssUpdatePrincipals);
        Assert.Empty(zone.GssUpdateProxyPrincipals);
        Assert.Empty(zone.UnsignedUpdateNetworks);
        if (seedZone)
        {
            Assert.True(zone.DynamicUpdateEnabled);
            Assert.Equal(["existing-key"], zone.UpdateTsigKeyNames);
        }

        IDnsNameOwnerRepository owners =
            scope.ServiceProvider.GetRequiredService<IDnsNameOwnerRepository>();
        Assert.Null(await owners.GetAsync(zone.Id, "unused.existing.example"));
    }
}

/// <summary>
///     Runs <see cref="SecureDynamicUpdateMigrationTestsBase" /> against SQLite.
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteSecureDynamicUpdateMigrationTests(SqliteEngineFixture fixture)
    : SecureDynamicUpdateMigrationTestsBase(fixture);

/// <summary>
///     Runs <see cref="SecureDynamicUpdateMigrationTestsBase" /> against PostgreSQL.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlSecureDynamicUpdateMigrationTests(PostgreSqlEngineFixture fixture)
    : SecureDynamicUpdateMigrationTestsBase(fixture);

/// <summary>
///     Runs <see cref="SecureDynamicUpdateMigrationTestsBase" /> against MySQL.
/// </summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlSecureDynamicUpdateMigrationTests(MySqlEngineFixture fixture)
    : SecureDynamicUpdateMigrationTestsBase(fixture);

/// <summary>
///     Runs <see cref="SecureDynamicUpdateMigrationTestsBase" /> against SQL Server.
/// </summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerSecureDynamicUpdateMigrationTests(SqlServerEngineFixture fixture)
    : SecureDynamicUpdateMigrationTestsBase(fixture);
