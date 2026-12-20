using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>
///     Runs <see cref="StatisticsRollupMigrationTestsBase" /> against SQLite in a temporary file.
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteStatisticsRollupMigrationTests(SqliteEngineFixture fixture)
    : StatisticsRollupMigrationTestsBase(fixture);

/// <summary>
///     This class runs <see cref="StatisticsRollupMigrationTestsBase" /> on PostgreSQL (real container). It
///     needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlStatisticsRollupMigrationTests(PostgreSqlEngineFixture fixture)
    : StatisticsRollupMigrationTestsBase(fixture);

/// <summary>
///     This class runs <see cref="StatisticsRollupMigrationTestsBase" /> on MySQL (real container). It needs
///     Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlStatisticsRollupMigrationTests(MySqlEngineFixture fixture)
    : StatisticsRollupMigrationTestsBase(fixture);

/// <summary>
///     This class runs <see cref="StatisticsRollupMigrationTestsBase" /> on SQL Server (real container). It
///     needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerStatisticsRollupMigrationTests(SqlServerEngineFixture fixture)
    : StatisticsRollupMigrationTestsBase(fixture);
