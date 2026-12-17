using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>
///     This class runs <see cref="QueryLogOutcomeMigrationTestsBase" /> on SQLite (a
///     temporary file, no Docker).
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteQueryLogOutcomeMigrationTests(SqliteEngineFixture fixture)
    : QueryLogOutcomeMigrationTestsBase(fixture);

/// <summary>
///     This class runs <see cref="QueryLogOutcomeMigrationTestsBase" /> on PostgreSQL
///     (real container). It needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlQueryLogOutcomeMigrationTests(PostgreSqlEngineFixture fixture)
    : QueryLogOutcomeMigrationTestsBase(fixture);

/// <summary>
///     This class runs <see cref="QueryLogOutcomeMigrationTestsBase" /> on MySQL (real
///     container). It needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlQueryLogOutcomeMigrationTests(MySqlEngineFixture fixture)
    : QueryLogOutcomeMigrationTestsBase(fixture);

/// <summary>
///     This class runs <see cref="QueryLogOutcomeMigrationTestsBase" /> on SQL Server
///     (real container). It needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerQueryLogOutcomeMigrationTests(SqlServerEngineFixture fixture)
    : QueryLogOutcomeMigrationTestsBase(fixture);
