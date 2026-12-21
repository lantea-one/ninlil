using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>Checks that upgrading a database with an existing DHCP scope gives it the refusal policy.</summary>
public abstract class DhcpScopeHostNameConflictPolicyMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Inserts a scope in the old schema, then reads the policy after upgrading.</summary>
    [Fact]
    public async Task MigrateAsync_WithExistingScope_DefaultsHostNameConflictPolicyToRefuse()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        List<string> migrations = [.. context.Database.GetMigrations()];
        int index = migrations.FindIndex(name =>
            name.EndsWith("_AddDhcpScopeHostNameConflictPolicy")
        );
        Assert.True(index > 0, "The DHCP host-name conflict policy migration is missing.");

        IMigrator migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[index - 1]);

        Guid id = Guid.NewGuid();
        await InsertScopeAsync(context, id, "legacy-dhcp");
        await migrator.MigrateAsync();

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        var scope = await read
            .ServiceProvider.GetRequiredService<IDhcpScopeRepository>()
            .GetByIdAsync(id);
        Assert.Equal(DhcpHostNameConflictPolicyEnum.Refuse, scope.HostNameConflictPolicy);
    }

    private string Quote(string name) =>
        fixture.Engine switch
        {
            StorageEngineEnum.MySql => $"`{name}`",
            StorageEngineEnum.SqlServer => $"[{name}]",
            _ => $"\"{name}\"",
        };

    // SQLite compares GUID text case-sensitively and EF binds it in uppercase.
    private static string Id(Guid id) => $"'{id.ToString().ToUpperInvariant()}'";

    private string Bool(bool value) =>
        fixture.Engine == StorageEngineEnum.PostgreSql
            ? (value ? "TRUE" : "FALSE")
            : (value ? "1" : "0");

    /// <summary>
    ///     This property is the SQL literal for the creation time of a scope row in the
    ///     column type the engine uses at the previous migration.
    /// </summary>
    private string CreatedLiteral =>
        fixture.Engine switch
        {
            StorageEngineEnum.PostgreSql => "'2026-01-01 00:00:00+00'",
            StorageEngineEnum.MySql => "'2026-01-01 00:00:00.000000'",
            _ => fixture.Engine == StorageEngineEnum.Sqlite
                ? "'2026-01-01 00:00:00.0000000+00:00'"
                : "'2026-01-01T00:00:00.0000000+00:00'",
        };

    /// <summary>
    ///     This property is the SQL literal for a one-hour lease duration in the column type the
    ///     engine uses at the previous migration: ticks on MySQL and SQL Server, a time text or
    ///     interval elsewhere.
    /// </summary>
    private string DurationLiteral =>
        fixture.Engine is StorageEngineEnum.MySql or StorageEngineEnum.SqlServer
            ? TimeSpan.FromHours(1).Ticks.ToString()
            : "'01:00:00'";

    private async Task InsertScopeAsync(NinlilDnsContext context, Guid id, string name)
    {
        string columns = string.Join(
            ", ",
            new[]
            {
                "Id",
                "CreatedAtUtc",
                "Name",
                "ProtocolVersion",
                "Kind",
                "RangeStartAddress",
                "RangeEndAddress",
                "SubnetPrefixLength",
                "IsDisabled",
                "DefaultLeaseDuration",
                "MaxLeaseDuration",
            }.Select(Quote)
        );

        await context.Database.ExecuteSqlRawAsync(
            $"INSERT INTO {Quote("NinlilDhcpScopes")} ({columns}) VALUES ("
                + $"{Id(id)}, {CreatedLiteral}, '{name}', 'IPv4', 'AddressAssignment', "
                + $"'10.0.0.1', '10.0.0.250', 24, {Bool(false)}, {DurationLiteral}, "
                + $"{DurationLiteral})"
        );
    }
}
