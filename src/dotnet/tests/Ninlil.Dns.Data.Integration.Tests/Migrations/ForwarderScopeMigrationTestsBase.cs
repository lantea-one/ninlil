using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>Checks that the scope migration preserves existing global forwarders on each relational engine.</summary>
public abstract class ForwarderScopeMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>A row inserted before the scope migration has neither a client nor a group.</summary>
    [Fact]
    public async Task MigrateAsync_ExistingForwarder_RemainsGlobal()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        List<string> migrations = [.. context.Database.GetMigrations()];
        int index = migrations.FindIndex(name => name.EndsWith("_AddForwarderScope"));
        Assert.True(index > 0, "The forwarder scope migration is missing.");
        IMigrator migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[index - 1]);

        Guid id = Guid.NewGuid();
        ISqlGenerationHelper helper = context.GetService<ISqlGenerationHelper>();
        string[] columns =
        [
            "Id",
            "CreatedAtUtc",
            "Name",
            "DefinitionString",
            "SortOrder",
            "IsDisabled",
        ];
        string table = helper.DelimitIdentifier("NinlilDnsForwarders");
        string names = string.Join(
            ", ",
            columns.Select(column => helper.DelimitIdentifier(column))
        );
        string insert =
            $"INSERT INTO {table} ({names}) VALUES ({{0}}, {{1}}, {{2}}, {{3}}, {{4}}, {{5}})";
        await context.Database.ExecuteSqlRawAsync(
            insert,
            id,
            DateTimeOffset.UtcNow,
            "LAN",
            "192.0.2.1",
            7,
            false
        );
        await migrator.MigrateAsync();

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        DnsForwarderEntity forwarder = await read
            .ServiceProvider.GetRequiredService<IDnsForwarderRepository>()
            .GetByIdAsync(id);
        Assert.Equal("LAN", forwarder.Name);
        Assert.Equal(7, forwarder.SortOrder);
        Assert.Null(forwarder.ClientId);
        Assert.Null(forwarder.ClientGroupId);
    }
}
