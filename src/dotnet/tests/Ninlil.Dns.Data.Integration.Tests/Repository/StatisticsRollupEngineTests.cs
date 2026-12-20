using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Extension;
using Ninlil.Dns.Data.EntityFrameworkCore.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>
///     Runs <see cref="StatisticsRollupTestsBase" /> against SQLite in a temporary file.
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteStatisticsRollupTests(SqliteEngineFixture fixture)
    : StatisticsRollupTestsBase(fixture);

/// <summary>
///     This class runs <see cref="StatisticsRollupTestsBase" /> on PostgreSQL (real container). It
///     needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlStatisticsRollupTests(PostgreSqlEngineFixture fixture)
    : StatisticsRollupTestsBase(fixture);

/// <summary>
///     This class runs <see cref="StatisticsRollupTestsBase" /> on MySQL (real container). It needs
///     Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlStatisticsRollupTests(MySqlEngineFixture fixture)
    : StatisticsRollupTestsBase(fixture)
{
    /// <summary>Changed-row reporting treats an unchanged write as a successful update.</summary>
    [Fact]
    public async Task Upsert_ReportsChangedRows_KeepsUnchangedGaugeAndCounter()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using NinlilDnsContext current = database.CreateContext();
        MySqlConnectionStringBuilder connection = new(current.Database.GetConnectionString())
        {
            UseAffectedRows = true,
        };
        DbContextOptionsBuilder<NinlilDnsContext> options = new();
        options.UseNinlilDnsMySql(connection.ConnectionString);
        await using NinlilDnsContext context = new(options.Options);
        IMetricRepository metrics = new MetricRepository(context);
        DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Guid node = Guid.NewGuid();
        MetricSample gauge = new(node, "dhcp-v4", "leases.active", 60, start, 4);
        await metrics.SetAsync([gauge]);
        await metrics.SetAsync([gauge]);
        await metrics.AddAsync([new(node, "dns", "queries.total", 60, start, 5)]);
        await metrics.AddAsync([new(node, "dns", "queries.total", 60, start, 0)]);

        Assert.Equal(
            4,
            Assert.Single(await metrics.QueryAsync("dhcp-v4", "leases.active", start, start)).Value
        );
        Assert.Equal(
            5,
            Assert.Single(await metrics.QueryAsync("dns", "queries.total", start, start)).Value
        );
    }
}

/// <summary>
///     This class runs <see cref="StatisticsRollupTestsBase" /> on SQL Server (real container). It
///     needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerStatisticsRollupTests(SqlServerEngineFixture fixture)
    : StatisticsRollupTestsBase(fixture);

/// <summary>
///     This class runs <see cref="StatisticsRollupTestsBase" /> on a MongoDB replica set (real
///     container). It
///     needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStatisticsRollupTests(MongoDbEngineFixture fixture)
    : StatisticsRollupTestsBase(fixture);
