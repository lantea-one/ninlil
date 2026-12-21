using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>Exercises the host-name conflict policy migration on Sqlite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteDhcpScopeHostNameConflictPolicyMigrationTests(SqliteEngineFixture fixture)
    : DhcpScopeHostNameConflictPolicyMigrationTestsBase(fixture);

/// <summary>Exercises the host-name conflict policy migration on PostgreSql.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlDhcpScopeHostNameConflictPolicyMigrationTests(
    PostgreSqlEngineFixture fixture
) : DhcpScopeHostNameConflictPolicyMigrationTestsBase(fixture);

/// <summary>Exercises the host-name conflict policy migration on MySql.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlDhcpScopeHostNameConflictPolicyMigrationTests(MySqlEngineFixture fixture)
    : DhcpScopeHostNameConflictPolicyMigrationTestsBase(fixture);

/// <summary>Exercises the host-name conflict policy migration on SqlServer.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerDhcpScopeHostNameConflictPolicyMigrationTests(
    SqlServerEngineFixture fixture
) : DhcpScopeHostNameConflictPolicyMigrationTestsBase(fixture);
