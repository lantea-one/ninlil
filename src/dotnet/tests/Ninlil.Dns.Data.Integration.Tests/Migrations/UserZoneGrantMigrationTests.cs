using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>Applies the grant migration to a fresh or populated relational database.</summary>
public abstract class UserZoneGrantMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Accounts without grants stay unrestricted after upgrading storage.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MigrateAsync_NewOrExistingDatabase_LeavesOrdinaryUsersUnrestricted(
        bool seedBeforeUpgrade
    )
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        List<string> migrations = [.. context.Database.GetMigrations()];
        int index = migrations.FindIndex(name =>
            name.EndsWith("_AddUserZoneGrants", StringComparison.Ordinal)
        );
        Assert.True(index > 0, "The user zone grant migration is missing.");

        Guid id = Guid.NewGuid();
        IMigrator migrator = context.GetService<IMigrator>();

        if (seedBeforeUpgrade)
        {
            await migrator.MigrateAsync(migrations[index - 1]);
            await LegacyUserSeed.InsertAsync(
                context,
                fixture.Engine,
                id,
                "operator",
                DateTimeOffset.UtcNow
            );
        }

        await migrator.MigrateAsync();
        if (!seedBeforeUpgrade)
            await LegacyUserSeed.InsertAsync(
                context,
                fixture.Engine,
                id,
                "operator",
                DateTimeOffset.UtcNow
            );

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        UserEntity user = await scope
            .ServiceProvider.GetRequiredService<IUserRepository>()
            .GetByIdAsync(id);
        Assert.NotNull(user);
        Assert.Equal("operator", user.UserName);
        Assert.Null(user.AllowedZoneIds);
        Assert.Equal(0, user.ZoneGrantVersion);
    }
}

/// <summary>Exercises the user zone grant migration on Sqlite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteUserZoneGrantMigrationTests(SqliteEngineFixture fixture)
    : UserZoneGrantMigrationTestsBase(fixture);

/// <summary>Exercises the user zone grant migration on PostgreSql.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlUserZoneGrantMigrationTests(PostgreSqlEngineFixture fixture)
    : UserZoneGrantMigrationTestsBase(fixture);

/// <summary>Exercises the user zone grant migration on MySql.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlUserZoneGrantMigrationTests(MySqlEngineFixture fixture)
    : UserZoneGrantMigrationTestsBase(fixture);

/// <summary>Exercises the user zone grant migration on SqlServer.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerUserZoneGrantMigrationTests(SqlServerEngineFixture fixture)
    : UserZoneGrantMigrationTestsBase(fixture);
