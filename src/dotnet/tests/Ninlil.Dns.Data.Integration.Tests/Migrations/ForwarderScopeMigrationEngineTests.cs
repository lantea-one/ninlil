using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>Exercises the forwarder scope migration on Sqlite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteForwarderScopeMigrationTests(SqliteEngineFixture fixture)
    : ForwarderScopeMigrationTestsBase(fixture);

/// <summary>Exercises the forwarder scope migration on PostgreSql.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlForwarderScopeMigrationTests(PostgreSqlEngineFixture fixture)
    : ForwarderScopeMigrationTestsBase(fixture);

/// <summary>Exercises the forwarder scope migration on MySql.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlForwarderScopeMigrationTests(MySqlEngineFixture fixture)
    : ForwarderScopeMigrationTestsBase(fixture);

/// <summary>Exercises the forwarder scope migration on SqlServer.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerForwarderScopeMigrationTests(SqlServerEngineFixture fixture)
    : ForwarderScopeMigrationTestsBase(fixture);
