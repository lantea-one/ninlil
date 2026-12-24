using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>Exercises the apex alias migration on Sqlite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteZoneAnameTargetMigrationTests(SqliteEngineFixture fixture)
    : ZoneAnameTargetMigrationTestsBase(fixture);

/// <summary>Exercises the apex alias migration on PostgreSql.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlZoneAnameTargetMigrationTests(PostgreSqlEngineFixture fixture)
    : ZoneAnameTargetMigrationTestsBase(fixture);

/// <summary>Exercises the apex alias migration on MySql.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlZoneAnameTargetMigrationTests(MySqlEngineFixture fixture)
    : ZoneAnameTargetMigrationTestsBase(fixture);

/// <summary>Exercises the apex alias migration on SqlServer.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerZoneAnameTargetMigrationTests(SqlServerEngineFixture fixture)
    : ZoneAnameTargetMigrationTestsBase(fixture);
