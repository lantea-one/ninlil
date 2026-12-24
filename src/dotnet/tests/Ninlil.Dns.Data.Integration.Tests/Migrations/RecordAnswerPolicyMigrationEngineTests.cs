using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>Exercises the record answer policy migration on Sqlite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteRecordAnswerPolicyMigrationTests(SqliteEngineFixture fixture)
    : RecordAnswerPolicyMigrationTestsBase(fixture);

/// <summary>Exercises the record answer policy migration on PostgreSql.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlRecordAnswerPolicyMigrationTests(PostgreSqlEngineFixture fixture)
    : RecordAnswerPolicyMigrationTestsBase(fixture);

/// <summary>Exercises the record answer policy migration on MySql.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlRecordAnswerPolicyMigrationTests(MySqlEngineFixture fixture)
    : RecordAnswerPolicyMigrationTestsBase(fixture);

/// <summary>Exercises the record answer policy migration on SqlServer.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerRecordAnswerPolicyMigrationTests(SqlServerEngineFixture fixture)
    : RecordAnswerPolicyMigrationTestsBase(fixture);
