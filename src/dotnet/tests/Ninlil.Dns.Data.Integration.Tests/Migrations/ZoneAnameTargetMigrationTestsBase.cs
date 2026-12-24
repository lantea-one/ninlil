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

/// <summary>Checks the apex alias migration on empty databases and when a zone already exists.</summary>
public abstract class ZoneAnameTargetMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Zones have no apex alias by default on both upgrade and fresh installation.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MigrateAsync_WithOrWithoutAnExistingZone_LeavesAnameDisabled(bool seedZone)
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        List<string> migrations = [.. context.Database.GetMigrations()];
        int index = migrations.FindIndex(name =>
            name.EndsWith("_AddZoneAnameTarget", StringComparison.Ordinal)
        );
        Assert.True(index > 0, "The apex alias migration is missing.");

        Guid id = Guid.NewGuid();
        const string zoneName = "existing.example";
        IMigrator migrator = context.GetService<IMigrator>();
        if (seedZone)
        {
            await migrator.MigrateAsync(migrations[index - 1]);
            await LegacyZoneSeed.InsertAsync(context, fixture.Engine, id, zoneName);
        }

        await migrator.MigrateAsync();
        if (!seedZone)
            await LegacyZoneSeed.InsertAsync(context, fixture.Engine, id, zoneName);

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        ZoneEntity zone = await read
            .ServiceProvider.GetRequiredService<IZoneRepository>()
            .GetByIdAsync(id);
        Assert.NotNull(zone);
        Assert.Equal(zoneName, zone.Name);
        Assert.Null(zone.AnameTarget);
    }
}
