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

/// <summary>Verifies that the answer policy migration works on fresh and populated relational databases.</summary>
public abstract class RecordAnswerPolicyMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Address rows with no policy stay unscoped and need no health check.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MigrateAsync_WithOrWithoutExistingRecords_LeavesPolicyUnset(
        bool seedBeforeUpgrade
    )
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        List<string> migrations = [.. context.Database.GetMigrations()];
        int index = migrations.FindIndex(name =>
            name.EndsWith("_AddRecordAnswerPolicy", StringComparison.Ordinal)
        );
        Assert.True(index > 0, "The record answer policy migration is missing.");

        Guid zoneId = Guid.NewGuid();
        Guid recordId = Guid.NewGuid();
        const string ownerName = "address.existing.example";
        const string dataJson = """{"address":"192.0.2.12"}""";
        IMigrator migrator = context.GetService<IMigrator>();

        async Task SeedAsync()
        {
            await LegacyZoneSeed.InsertAsync(context, fixture.Engine, zoneId, "existing.example");
            await LegacyRecordSeed.InsertAsync(
                context,
                fixture.Engine,
                zoneId,
                recordId,
                ownerName,
                dataJson,
                300
            );
        }

        if (seedBeforeUpgrade)
        {
            await migrator.MigrateAsync(migrations[index - 1]);
            await SeedAsync();
        }

        await migrator.MigrateAsync();
        if (!seedBeforeUpgrade)
            await SeedAsync();

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        RecordEntity record = await read
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .GetByIdAsync(recordId);
        Assert.NotNull(record);
        Assert.Equal(ownerName, record.Name);
        Assert.Equal(dataJson, record.DataJson);
        Assert.Null(record.ClientGroupId);
        Assert.Null(record.FailoverPriority);
        Assert.False(record.HasAnswerPolicy());
    }
}
