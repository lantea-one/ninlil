using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.ApplicationHistory;

/// <summary>Exercises application log queries on a fresh database for each engine.</summary>
public abstract class LogRepositoryTestsBase(EngineFixtureBase fixture)
{
    private const string Audit = "test.audit";
    private const string Server = "test.server";
    private static readonly DateTimeOffset Boundary = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Time and severity boundaries are inclusive and tied pages do not repeat rows.</summary>
    [Fact]
    public async Task SearchAsync_WithSeverityCategoryAndTiedTimestamps_PagesMatchingEntries()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        ILogRepository repository = scope.ServiceProvider.GetRequiredService<ILogRepository>();
        foreach (
            LogEntity entry in new[]
            {
                Entry(2, Boundary, Audit, LogSeverityEnum.Critical),
                Entry(4, Boundary, Audit, LogSeverityEnum.Information),
                Entry(5, Boundary.AddSeconds(-1), Audit, LogSeverityEnum.Error),
                Entry(6, Boundary, Server, LogSeverityEnum.Critical),
                Entry(7, Boundary, Audit + " ", LogSeverityEnum.Critical),
                Entry(8, Boundary, Audit.ToUpperInvariant(), LogSeverityEnum.Critical),
                Entry(3, Boundary, Audit, LogSeverityEnum.Warning),
                Entry(1, Boundary.AddSeconds(1), Audit, LogSeverityEnum.Error),
            }
        )
            await repository.AddAsync(entry);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        IReadOnlyList<LogEntity> first = [];
        Exception searchError = await Record.ExceptionAsync(async () =>
            first = await repository.SearchAsync(
                Boundary,
                Boundary.AddSeconds(1),
                LogSeverityEnum.Warning,
                Audit,
                0,
                2
            )
        );
        Assert.Null(searchError);
        IReadOnlyList<LogEntity> second = await repository.SearchAsync(
            Boundary,
            Boundary.AddSeconds(1),
            LogSeverityEnum.Warning,
            Audit,
            2,
            2
        );

        Assert.Equal([Id(1), Id(3)], first.Select(entry => entry.Id));
        Assert.Equal(Id(2), Assert.Single(second).Id);
        Assert.Equal(
            3,
            await repository.CountAsync(
                Boundary,
                Boundary.AddSeconds(1),
                LogSeverityEnum.Warning,
                Audit
            )
        );
    }

    /// <summary>Retention deletes one bounded batch at a time and leaves other categories intact.</summary>
    [Fact]
    public async Task DeleteOlderThanAsync_WithMultipleCategories_DeletesOnlyExpiredEntriesInOneCategory()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        ILogRepository repository = scope.ServiceProvider.GetRequiredService<ILogRepository>();
        foreach (
            LogEntity entry in new[]
            {
                Entry(1, Boundary.AddSeconds(-2), Audit, LogSeverityEnum.Information),
                Entry(2, Boundary.AddSeconds(-1), Audit, LogSeverityEnum.Information),
                Entry(3, Boundary, Audit, LogSeverityEnum.Information),
                Entry(4, Boundary.AddSeconds(-3), Server, LogSeverityEnum.Information),
            }
        )
            await repository.AddAsync(entry);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        Assert.Equal(0, await repository.DeleteOlderThanAsync(Boundary, Audit, 0));
        Assert.Equal(1, await repository.DeleteOlderThanAsync(Boundary, Audit, 1));
        await using AsyncServiceScope readScope = database.Services.CreateAsyncScope();
        ILogRepository reader = readScope.ServiceProvider.GetRequiredService<ILogRepository>();
        Assert.Null(await reader.GetByIdAsync(Id(1)));
        Assert.NotNull(await reader.GetByIdAsync(Id(2)));

        Assert.Equal(1, await repository.DeleteOlderThanAsync(Boundary, Audit, 5));
        Assert.Equal(0, await repository.DeleteOlderThanAsync(Boundary, Audit, 5));
        Assert.Equal(
            1,
            await repository.CountAsync(
                Boundary.AddSeconds(-5),
                Boundary,
                LogSeverityEnum.Trace,
                Audit
            )
        );
        Assert.Equal(
            1,
            await repository.CountAsync(
                Boundary.AddSeconds(-5),
                Boundary,
                LogSeverityEnum.Trace,
                Server
            )
        );
    }

    private static LogEntity Entry(
        int id,
        DateTimeOffset timestamp,
        string category,
        LogSeverityEnum severity
    ) =>
        new()
        {
            Id = Id(id),
            CreatedAtUtc = timestamp,
            TimestampUtc = timestamp,
            Category = category,
            Severity = severity,
            Message = $"Event {id}",
        };

    private static Guid Id(int id) => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)id);
}

/// <summary>Checks application log storage in SQLite without a container.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteLogRepositoryTests(SqliteEngineFixture fixture)
    : LogRepositoryTestsBase(fixture);

/// <summary>Checks application log storage in PostgreSQL.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlLogRepositoryTests(PostgreSqlEngineFixture fixture)
    : LogRepositoryTestsBase(fixture);

/// <summary>Checks application log storage in MySQL.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlLogRepositoryTests(MySqlEngineFixture fixture)
    : LogRepositoryTestsBase(fixture);

/// <summary>Checks application log storage in SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerLogRepositoryTests(SqlServerEngineFixture fixture)
    : LogRepositoryTestsBase(fixture);

/// <summary>Checks application log storage in MongoDB.</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbLogRepositoryTests(MongoDbEngineFixture fixture)
    : LogRepositoryTestsBase(fixture);

/// <summary>Checks that application log storage also works in standalone MongoDB.</summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneLogRepositoryTests(MongoDbStandaloneEngineFixture fixture)
    : LogRepositoryTestsBase(fixture);
