using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Data.MongoDb;
using Ninlil.Dns.Data.MongoDb.Maintenance;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.ApplicationHistory;

/// <summary>Verifies the log index migration with both empty and populated databases.</summary>
public abstract class RelationalLogMigrationTestsBase(EngineFixtureBase fixture)
{
    private const string Category = "test.server";
    private static readonly DateTimeOffset BaseTime = new(2026, 1, 1, 2, 3, 4, TimeSpan.Zero);

    /// <summary>Upgrading an existing log preserves its message and queryable event time.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MigrateAsync_WithOrWithoutExistingLogRows_IndexesApplicationLogs(bool withRow)
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        string[] migrations = [.. context.Database.GetMigrations()];
        int index = Array.FindIndex(
            migrations,
            name => name.EndsWith("_IndexApplicationLogsByCategory", StringComparison.Ordinal)
        );
        Assert.True(index > 0);
        IMigrator migrator = context.GetService<IMigrator>();
        DateTimeOffset time =
            fixture.Engine == StorageEngineEnum.Sqlite
                ? BaseTime.AddTicks(9_999_999).ToOffset(TimeSpan.FromMinutes(-150))
                : BaseTime;

        if (withRow)
        {
            await migrator.MigrateAsync(migrations[index - 1]);
            await SeedAsync(context, time);
        }
        await migrator.MigrateAsync();
        await AssertRowsAsync(database, time, withRow);

        if (withRow && fixture.Engine == StorageEngineEnum.Sqlite)
        {
            // A rollback and upgrade round trip preserves the instant as well as the initial
            // conversion. Use a fraction one tick before the next second to detect rounding.
            await migrator.MigrateAsync(migrations[index - 1]);
            await migrator.MigrateAsync();
            await AssertRowsAsync(database, time, withRow);
        }
    }

    private Task SeedAsync(NinlilDnsContext context, DateTimeOffset time)
    {
        string Quote(string column) => LegacyZoneSeed.Quote(fixture.Engine, column);
        string columns = string.Join(
            ", ",
            new[]
            {
                "Id",
                "TimestampUtc",
                "CreatedAtUtc",
                "Severity",
                "Category",
                "Message",
            }.Select(Quote)
        );
        string sql =
            $"INSERT INTO {Quote("NinlilDnsLogs")} ({columns}) VALUES "
            + "({0}, {1}, {2}, {3}, {4}, {5})";
        return context.Database.ExecuteSqlRawAsync(
            sql,
            Guid.NewGuid(),
            time,
            BaseTime,
            "Information",
            Category,
            "Host ready"
        );
    }

    private static async Task AssertRowsAsync(
        EngineDatabase database,
        DateTimeOffset time,
        bool withRow
    )
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        ILogRepository repository = scope.ServiceProvider.GetRequiredService<ILogRepository>();
        IReadOnlyList<LogEntity> rows = await repository.SearchAsync(
            time,
            time,
            LogSeverityEnum.Information,
            Category,
            0,
            1
        );
        if (!withRow)
        {
            Assert.Empty(rows);
            return;
        }

        LogEntity entry = Assert.Single(rows);
        Assert.Equal("Host ready", entry.Message);
        Assert.Equal(time, entry.TimestampUtc);
    }
}

/// <summary>Checks the log migration using a SQLite database.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteLogMigrationTests(SqliteEngineFixture fixture)
    : RelationalLogMigrationTestsBase(fixture);

/// <summary>Checks the log migration using a PostgreSQL database.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlLogMigrationTests(PostgreSqlEngineFixture fixture)
    : RelationalLogMigrationTestsBase(fixture);

/// <summary>Checks the log migration using a MySQL database.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlLogMigrationTests(MySqlEngineFixture fixture)
    : RelationalLogMigrationTestsBase(fixture);

/// <summary>Checks the log migration using a SQL Server database.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerLogMigrationTests(SqlServerEngineFixture fixture)
    : RelationalLogMigrationTestsBase(fixture);

/// <summary>Checks MongoDB startup against a document written using the driver's timestamp representation.</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbLogMigrationTests(MongoDbEngineFixture fixture)
{
    /// <summary>A retry preserves the converted timestamp, including its sub-millisecond ticks.</summary>
    [Fact]
    public async Task RunAsync_WithLegacyLogDocument_NormalizesTimestampToUtcTicks()
    {
        const string category = "test.server";
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        NinlilDnsMongoContext context =
            scope.ServiceProvider.GetRequiredService<NinlilDnsMongoContext>();
        IMongoCollection<BsonDocument> logs = context.Database.GetCollection<BsonDocument>(
            context.Logs.CollectionNamespace.CollectionName
        );
        DateTimeOffset localTime = new DateTimeOffset(
            2026,
            1,
            1,
            2,
            3,
            4,
            TimeSpan.FromHours(2)
        ).AddTicks(1_234_567);
        await logs.InsertOneAsync(
            new BsonDocument
            {
                ["_id"] = new BsonBinaryData(Guid.NewGuid(), GuidRepresentation.Standard),
                [nameof(LogEntity.CreatedAtUtc)] = new BsonDocument
                {
                    ["DateTime"] = new BsonDateTime(localTime.UtcDateTime),
                    ["Ticks"] = localTime.Ticks,
                    ["Offset"] = 120,
                },
                [nameof(LogEntity.TimestampUtc)] = new BsonDocument
                {
                    ["DateTime"] = new BsonDateTime(localTime.UtcDateTime),
                    ["Ticks"] = localTime.Ticks,
                    ["Offset"] = 120,
                },
                [nameof(LogEntity.Severity)] = "Information",
                [nameof(LogEntity.Category)] = category,
                [nameof(LogEntity.Message)] = "Host ready",
            }
        );

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);
        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        ILogRepository repository = scope.ServiceProvider.GetRequiredService<ILogRepository>();
        LogEntity row = Assert.Single(
            await repository.SearchAsync(
                localTime,
                localTime,
                LogSeverityEnum.Information,
                category,
                0,
                1
            )
        );
        Assert.Equal(localTime.UtcTicks, row.TimestampUtc.Ticks);
        Assert.Equal(TimeSpan.Zero, row.TimestampUtc.Offset);
        Assert.Equal("Host ready", row.Message);
    }
}
