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

/// <summary>Verifies that applying the rollup schema keeps older metric samples readable.</summary>
public abstract class StatisticsRollupMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>A sample already on disk keeps its value and timestamp without joining the new rollup series.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Migrate_WithLegacyMetrics_PreservesSamplesOutsideTheRollupSeries(
        bool duplicate
    )
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        List<string> migrations = [.. context.Database.GetMigrations()];
        int index = migrations.FindIndex(name =>
            name.EndsWith("_AddStatisticsRollups", StringComparison.Ordinal)
        );
        Assert.True(index > 0, "The rollup schema requires a migration in each provider.");
        await context.GetService<IMigrator>().MigrateAsync(migrations[index - 1]);

        DateTimeOffset bucket = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset measuredAt = bucket.AddTicks(
            fixture.Engine == StorageEngineEnum.Sqlite ? 1_234_567 : 1_234_560
        );
        Guid id = Guid.NewGuid();
        Guid duplicateId = Guid.NewGuid();
        string columns = string.Join(
            ", ",
            new[] { "Id", "CreatedAtUtc", "TimestampUtc", "Category", "Name", "Value" }.Select(
                Quote
            )
        );
        string sql =
            "INSERT INTO "
            + Quote("NinlilDnsMetrics")
            + " ("
            + columns
            + ") VALUES ({0}, {1}, {2}, {3}, {4}, {5})";
        await context.Database.ExecuteSqlRawAsync(
            sql,
            id,
            measuredAt,
            measuredAt,
            "dns",
            "queries.total",
            2.0
        );
        if (duplicate)
            await context.Database.ExecuteSqlRawAsync(
                sql,
                duplicateId,
                measuredAt,
                measuredAt,
                "dns",
                "queries.total",
                4.0
            );
        bool testOffset = duplicate && fixture.Engine == StorageEngineEnum.Sqlite;
        if (testOffset)
        {
            // SQLite stores both offsets in legacy text even though they describe the same instant.
            DateTimeOffset offsetTimestamp = measuredAt.ToOffset(TimeSpan.FromMinutes(330));
            await context.Database.ExecuteSqlRawAsync(
                sql,
                Guid.NewGuid(),
                offsetTimestamp,
                offsetTimestamp,
                "dns",
                "queries.total",
                6.0
            );
        }

        await context.Database.MigrateAsync();

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IMetricRepository metrics = scope.ServiceProvider.GetRequiredService<IMetricRepository>();
        IReadOnlyList<MetricEntity> samples = await metrics.QueryAsync(
            "dns",
            "queries.total",
            measuredAt,
            measuredAt
        );
        Assert.Equal(
            testOffset ? 3
                : duplicate ? 2
                : 1,
            samples.Count
        );
        Assert.All(
            samples,
            sample =>
            {
                Assert.Equal(measuredAt, sample.TimestampUtc);
                Assert.Equal(0, sample.BucketSeconds);
                Assert.Equal(sample.Id, sample.NodeId);
            }
        );
        Assert.Equal(2, Assert.Single(samples, sample => sample.Id == id).Value);
        if (duplicate)
            Assert.Equal(4, Assert.Single(samples, sample => sample.Id == duplicateId).Value);

        Assert.Empty(await metrics.ListNodeIdsAsync(bucket, bucket.AddHours(1)));
        await metrics.AddAsync([new(Guid.NewGuid(), "dns", "queries.total", 60, bucket, 3)]);
        Assert.Equal(
            3,
            Assert
                .Single(
                    await metrics.SumByNameAsync("dns", null, 60, bucket, bucket.AddHours(1), null)
                )
                .Value
        );
    }

    private string Quote(string identifier) =>
        fixture.Engine switch
        {
            StorageEngineEnum.MySql => $"`{identifier}`",
            StorageEngineEnum.SqlServer => $"[{identifier}]",
            _ => $"\"{identifier}\"",
        };
}
