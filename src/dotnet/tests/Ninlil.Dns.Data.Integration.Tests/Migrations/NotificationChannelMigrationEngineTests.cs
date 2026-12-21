using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>
///     This class runs <see cref="NotificationChannelMigrationTestsBase" /> on SQLite (a temporary file,
///     no Docker).
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteNotificationChannelMigrationTests(SqliteEngineFixture fixture)
    : NotificationChannelMigrationTestsBase(fixture);

/// <summary>
///     This class runs <see cref="NotificationChannelMigrationTestsBase" /> on PostgreSQL (real
///     container). It needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlNotificationChannelMigrationTests(PostgreSqlEngineFixture fixture)
    : NotificationChannelMigrationTestsBase(fixture);

/// <summary>
///     This class runs <see cref="NotificationChannelMigrationTestsBase" /> on MySQL (real container). It
///     needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlNotificationChannelMigrationTests(MySqlEngineFixture fixture)
    : NotificationChannelMigrationTestsBase(fixture);

/// <summary>
///     This class runs <see cref="NotificationChannelMigrationTestsBase" /> on SQL Server (real
///     container). It needs Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerNotificationChannelMigrationTests(SqlServerEngineFixture fixture)
    : NotificationChannelMigrationTestsBase(fixture);
