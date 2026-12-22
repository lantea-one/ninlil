using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Data.Abstractions.Options;
using Ninlil.Dns.Data.Abstractions.Topology;
using Ninlil.Dns.Data.EntityFrameworkCore.Topology;

// Define our namespace.
namespace Ninlil.Dns.Data.Tests;

/// <summary>
///     These tests cover <see cref="StorageConnectionStringComposer" /> and the PostgreSQL, MySQL
///     and SQL Server composers behind it. They compose strings in memory and read the result
///     back; no driver connects. Every connection string carries a password, so the tests also
///     prove that no refusal message leaks it.
/// </summary>
public sealed class RelationalConnectionStringComposerTests
{
    private const string PostgreSqlSingle =
        "Host=primary;Database=ninlil;Username=u;Password=hunter2";
    private const string PostgreSqlMulti = "Host=a,b;Database=ninlil;Username=u;Password=hunter2";
    private const string MySqlSingle = "Server=primary;Database=ninlil;User=u;Password=hunter2";
    private const string SqlServerSingle =
        "Server=primary;Database=ninlil;User Id=u;Password=hunter2;TrustServerCertificate=True";

    private static StorageOptions Options(
        StorageEngineEnum engine,
        string primary,
        string replica = ""
    )
    {
        StorageOptions options = new() { Engine = engine, ConnectionString = primary };
        options.ReadReplica.ConnectionString = replica;
        return options;
    }

    private static DatabaseStartupRefusedException Refused(StorageOptions options)
    {
        DatabaseStartupRefusedException refusal = Assert.Throws<DatabaseStartupRefusedException>(
            () =>
                StorageConnectionStringComposer.Compose(options)
        );
        Assert.DoesNotContain("hunter2", refusal.Message);
        return refusal;
    }

    /// <summary>
    ///     With no topology options to apply, the composer retains the exact source string and
    ///     produces no replica or warnings.
    /// </summary>
    [Theory]
    [InlineData(StorageEngineEnum.Sqlite, "Data Source=/tmp/x.sqlite3")]
    [InlineData(StorageEngineEnum.PostgreSql, PostgreSqlSingle)]
    [InlineData(StorageEngineEnum.MySql, MySqlSingle)]
    [InlineData(StorageEngineEnum.SqlServer, SqlServerSingle)]
    public void Compose_WithNoClusterSetting_ReturnsTheOperatorsStringUnchanged(
        StorageEngineEnum engine,
        string connectionString
    )
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(engine, connectionString)
        );

        Assert.Equal(connectionString, strings.Primary);
        Assert.Null(strings.Replica);
        Assert.Empty(strings.Warnings);
        Assert.Equal(connectionString, strings.SourceConnectionString);
    }

    /// <summary>
    ///     MongoDB topology uses a separate URL composer and the relational entry point rejects
    ///     it.
    /// </summary>
    [Fact]
    public void Compose_ForMongoDb_IsNotSupported()
    {
        Assert.Throws<NotSupportedException>(() =>
            StorageConnectionStringComposer.Compose(Options(StorageEngineEnum.MongoDb, "x"))
        );
    }

    /// <summary>
    ///     Changing either the engine or connection string invalidates the composition cache key.
    /// </summary>
    [Fact]
    public void IsComposedFrom_AfterTheStorageSwitchChangesTheOptions_IsFalse()
    {
        StorageOptions options = Options(StorageEngineEnum.PostgreSql, PostgreSqlSingle);
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(options);

        Assert.True(strings.IsComposedFrom(options));
        options.ConnectionString = PostgreSqlMulti;
        Assert.False(strings.IsComposedFrom(options));
        options.ConnectionString = PostgreSqlSingle;
        options.Engine = StorageEngineEnum.MySql;
        Assert.False(strings.IsComposedFrom(options));
    }

    // PostgreSQL

    /// <summary>
    ///     A primary host list gets a writable-session requirement so connections can select the
    ///     writer.
    /// </summary>
    [Fact]
    public void PostgreSql_PrimaryWithSeveralHosts_GetsReadWriteByDefault()
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(StorageEngineEnum.PostgreSql, PostgreSqlMulti)
        );

        Assert.Contains("Target Session Attributes=read-write", strings.Primary);
        Assert.Contains("Host=a,b", strings.Primary);
    }

    /// <summary>
    ///     A single PostgreSQL writer needs no injected session selection defaults.
    /// </summary>
    [Fact]
    public void PostgreSql_PrimaryWithOneHost_StaysUnchangedEvenWithoutOptions()
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(StorageEngineEnum.PostgreSql, PostgreSqlSingle)
        );

        Assert.Equal(PostgreSqlSingle, strings.Primary);
    }

    /// <summary>
    ///     The driver string carries the selected session target, host balancing and recheck
    ///     interval.
    /// </summary>
    [Fact]
    public void PostgreSql_EveryPrimaryOption_LandsInTheString()
    {
        StorageOptions options = Options(StorageEngineEnum.PostgreSql, PostgreSqlMulti);
        options.PostgreSql.TargetSessionAttributes = "Primary";
        options.PostgreSql.LoadBalanceHosts = true;
        options.PostgreSql.HostRecheckSeconds = 3;

        string primary = StorageConnectionStringComposer.Compose(options).Primary;

        Assert.Contains("Target Session Attributes=primary", primary);
        Assert.Contains("Load Balance Hosts=True", primary);
        Assert.Contains("Host Recheck Seconds=3", primary);
    }

    /// <summary>
    ///     Primary configuration rejects targets that can choose a standby or fail driver parsing.
    /// </summary>
    [Theory]
    [InlineData("Standby")]
    [InlineData("PreferStandby")]
    [InlineData("Any")]
    [InlineData("nonsense")]
    public void PostgreSql_PrimaryAttributesOtherThanReadWriteOrPrimary_AreRefused(string value)
    {
        StorageOptions options = Options(StorageEngineEnum.PostgreSql, PostgreSqlMulti);
        options.PostgreSql.TargetSessionAttributes = value;

        Assert.Contains("TargetSessionAttributes", Refused(options).Message);
    }

    /// <summary>
    ///     A conflict between the setting and the string identifies both targeted session values.
    /// </summary>
    [Fact]
    public void PostgreSql_AnOptionThatContradictsTheString_IsRefusedNamingBothValues()
    {
        StorageOptions options = Options(
            StorageEngineEnum.PostgreSql,
            PostgreSqlMulti + ";Target Session Attributes=primary"
        );
        options.PostgreSql.TargetSessionAttributes = "ReadWrite";

        DatabaseStartupRefusedException refusal = Refused(options);

        Assert.Contains("read-write", refusal.Message);
        Assert.Contains("primary", refusal.Message);
    }

    /// <summary>
    ///     Supported spellings of the driver option all prevent a conflicting value from being
    ///     added.
    /// </summary>
    [Theory]
    [InlineData("TargetSessionAttributes=primary")]
    [InlineData("Target_Session_Attributes=primary")]
    [InlineData("target session attributes=primary")]
    public void PostgreSql_EverySpellingOfTheKey_CountsAsPresent(string spelling)
    {
        StorageOptions options = Options(
            StorageEngineEnum.PostgreSql,
            PostgreSqlMulti + ";" + spelling
        );
        options.PostgreSql.TargetSessionAttributes = "ReadWrite";

        Refused(options);
    }

    /// <summary>
    ///     An explicit setting equal to the driver's existing target leaves the source text
    ///     intact.
    /// </summary>
    [Fact]
    public void PostgreSql_AnOptionThatMatchesTheString_IsAccepted()
    {
        string source = PostgreSqlMulti + ";Target Session Attributes=read-write";
        StorageOptions options = Options(StorageEngineEnum.PostgreSql, source);
        options.PostgreSql.TargetSessionAttributes = "ReadWrite";

        Assert.Equal(source, StorageConnectionStringComposer.Compose(options).Primary);
    }

    /// <summary>
    ///     A supplied host-balancing value cannot silently replace the operator's opposite value.
    /// </summary>
    [Fact]
    public void PostgreSql_LoadBalanceContradictingTheString_IsRefused()
    {
        StorageOptions options = Options(
            StorageEngineEnum.PostgreSql,
            PostgreSqlSingle + ";Load Balance Hosts=false"
        );
        options.PostgreSql.LoadBalanceHosts = true;

        Assert.Contains("LoadBalanceHosts", Refused(options).Message);
    }

    /// <summary>
    ///     The replica list can balance across standbys while the primary list retains its
    ///     writable target.
    /// </summary>
    [Fact]
    public void PostgreSql_ReplicaDefaults_PreferStandbyAndLoadBalancing()
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(
                StorageEngineEnum.PostgreSql,
                PostgreSqlMulti,
                "Host=r1,r2;Database=ninlil;Username=u;Password=hunter2"
            )
        );

        Assert.Contains("Target Session Attributes=prefer-standby", strings.Replica);
        Assert.Contains("Load Balance Hosts=True", strings.Replica);
        Assert.Contains("Host=r1,r2", strings.Replica);
        Assert.Contains("Target Session Attributes=read-write", strings.Primary);
        Assert.DoesNotContain("Load Balance Hosts", strings.Primary);
    }

    /// <summary>
    ///     A single named replica requires neither a target session attribute nor host balancing.
    /// </summary>
    [Fact]
    public void PostgreSql_ReplicaWithASingleHost_GetsNoTargetSessionAttributesOrBalancing()
    {
        // Npgsql refuses a Target Session Attributes value other than Any on a single host.
        string replica = StorageConnectionStringComposer
            .Compose(
                Options(
                    StorageEngineEnum.PostgreSql,
                    PostgreSqlSingle,
                    "Host=standby;Database=ninlil;Username=u;Password=hunter2"
                )
            )
            .Replica;

        Assert.DoesNotContain("Target Session Attributes", replica);
        Assert.DoesNotContain("Load Balance Hosts", replica);
        Assert.Equal("standby", new Npgsql.NpgsqlConnectionStringBuilder(replica).Host);
        using Npgsql.NpgsqlConnection connection = new(replica);
    }

    /// <summary>
    ///     Explicit standby, balancing and recheck settings are applied to the replica
    ///     independently of the primary.
    /// </summary>
    [Fact]
    public void PostgreSql_ReplicaOptions_LandInTheReplicaString()
    {
        StorageOptions options = Options(
            StorageEngineEnum.PostgreSql,
            PostgreSqlSingle,
            "Host=r1,r2;Database=ninlil;Username=u;Password=hunter2"
        );
        options.PostgreSql.ReplicaTargetSessionAttributes = "Standby";
        options.PostgreSql.LoadBalanceHosts = false;
        options.PostgreSql.HostRecheckSeconds = 20;

        string replica = StorageConnectionStringComposer.Compose(options).Replica;

        Assert.Contains("Target Session Attributes=standby", replica);
        Assert.Contains("Load Balance Hosts=False", replica);
        Assert.Contains("Host Recheck Seconds=20", replica);
    }

    /// <summary>
    ///     Selecting a writer from the PostgreSQL replica options is rejected at startup.
    /// </summary>
    [Theory]
    [InlineData("ReadWrite")]
    [InlineData("Primary")]
    public void PostgreSql_ReplicaAttributesThatReachThePrimary_AreRefused(string value)
    {
        StorageOptions options = Options(
            StorageEngineEnum.PostgreSql,
            PostgreSqlSingle,
            "Host=r;Database=ninlil;Password=hunter2"
        );
        options.PostgreSql.ReplicaTargetSessionAttributes = value;

        Assert.Contains("ReplicaTargetSessionAttributes", Refused(options).Message);
    }

    /// <summary>
    ///     A writable-session target already embedded in the replica string is also rejected.
    /// </summary>
    [Fact]
    public void PostgreSql_ReplicaStringWithReadWrite_IsRefused()
    {
        StorageOptions options = Options(
            StorageEngineEnum.PostgreSql,
            PostgreSqlSingle,
            "Host=r;Database=ninlil;Password=hunter2;Target Session Attributes=read-write"
        );

        Refused(options);
    }

    /// <summary>
    ///     A replica pointing to the writer's database is allowed with a warning that omits
    ///     credentials.
    /// </summary>
    [Fact]
    public void PostgreSql_ReplicaOnTheSameHostAndDatabase_WarnsOnly()
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(StorageEngineEnum.PostgreSql, PostgreSqlSingle, PostgreSqlSingle)
        );

        Assert.Single(strings.Warnings);
        Assert.DoesNotContain("hunter2", strings.Warnings[0]);
        Assert.NotNull(strings.Replica);
    }

    /// <summary>
    ///     Warning detection compares effective PostgreSQL ports, including implicit defaults, and
    ///     normalizes host name case.
    /// </summary>
    [Theory]
    [InlineData(
        "Host=localhost;Port=5432;Database=ninlil",
        "Host=localhost;Port=5433;Database=ninlil",
        0
    )]
    [InlineData(
        "Host=localhost;Port=5432;Database=ninlil",
        "Host=localhost:5433;Database=ninlil",
        0
    )]
    [InlineData("Host=localhost:5432;Database=ninlil", "Host=localhost;Database=ninlil", 1)]
    [InlineData("Host=localhost;Database=ninlil", "Host=LOCALHOST;Port=5432;Database=ninlil", 1)]
    public void PostgreSql_ReplicaOnTheSameHostNameWithAnotherPort_WarnsOnlyWhenThePortMatches(
        string primary,
        string replica,
        int expectedWarnings
    )
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(StorageEngineEnum.PostgreSql, primary, replica)
        );

        Assert.Equal(expectedWarnings, strings.Warnings.Count);
    }

    /// <summary>
    ///     Separate MySQL ports on one host are treated as different endpoints for warnings.
    /// </summary>
    [Fact]
    public void MySql_ReplicaOnTheSameHostNameWithAnotherPort_DoesNotWarn()
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(
                StorageEngineEnum.MySql,
                "Server=localhost;Port=3306;Database=ninlil;User=u;Password=hunter2",
                "Server=localhost;Port=3307;Database=ninlil;User=u;Password=hunter2"
            )
        );

        Assert.Empty(strings.Warnings);
    }

    /// <summary>
    ///     A malformed replica string is rejected without disclosing its credentials.
    /// </summary>
    [Fact]
    public void PostgreSql_UnparseableReplicaString_IsRefusedWithoutTheString()
    {
        StorageOptions options = Options(
            StorageEngineEnum.PostgreSql,
            PostgreSqlSingle,
            "this is not; a connection string=hunter2=="
        );

        Refused(options);
    }

    // MySQL

    /// <summary>
    ///     Failover can be selected explicitly for the MySQL primary host list.
    /// </summary>
    [Fact]
    public void MySql_FailOverPrimary_LandsInTheString()
    {
        StorageOptions options = Options(
            StorageEngineEnum.MySql,
            "Server=a,b;Database=ninlil;User=u;Password=hunter2"
        );
        options.MySql.LoadBalance = "FailOver";

        Assert.Contains(
            "Load Balance=FailOver",
            StorageConnectionStringComposer.Compose(options).Primary
        );
    }

    /// <summary>
    ///     A primary list cannot use a balancing policy that can select a read replica for writes.
    /// </summary>
    [Theory]
    [InlineData("RoundRobin")]
    [InlineData("Random")]
    [InlineData("LeastConnections")]
    public void MySql_PrimaryModeOtherThanFailOver_IsRefused(string mode)
    {
        StorageOptions options = Options(StorageEngineEnum.MySql, MySqlSingle);
        options.MySql.LoadBalance = mode;

        Assert.Contains("FailOver", Refused(options).Message);
    }

    /// <summary>
    ///     A MySQL alias for the load-balancing key participates in the same conflict checks.
    /// </summary>
    [Fact]
    public void MySql_TheSynonymKeyInTheString_CountsAsPresent()
    {
        StorageOptions options = Options(
            StorageEngineEnum.MySql,
            "Server=a,b;Database=ninlil;User=u;Password=hunter2;LoadBalance=Random"
        );
        options.MySql.LoadBalance = "FailOver";

        Refused(options);
    }

    /// <summary>
    ///     A round-robin setting already embedded in a multi-host primary string is rejected.
    /// </summary>
    [Fact]
    public void MySql_MultiHostPrimaryStringWithRoundRobin_IsRefused()
    {
        StorageOptions options = Options(
            StorageEngineEnum.MySql,
            "Server=a,b;Database=ninlil;User=u;Password=hunter2;Load Balance=RoundRobin"
        );

        Refused(options);
    }

    /// <summary>
    ///     A load-balancing mode in a single-host primary string leaves the supplied text
    ///     unchanged.
    /// </summary>
    [Fact]
    public void MySql_SingleHostPrimaryStringWithRoundRobin_IsLeftAlone()
    {
        string source = MySqlSingle + ";Load Balance=RoundRobin";

        Assert.Equal(
            source,
            StorageConnectionStringComposer
                .Compose(Options(StorageEngineEnum.MySql, source))
                .Primary
        );
    }

    /// <summary>
    ///     A multi-host MySQL replica list gets round robin without changing the primary string.
    /// </summary>
    [Fact]
    public void MySql_ReplicaDefaultsToRoundRobinOnSeveralHosts()
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(
                StorageEngineEnum.MySql,
                MySqlSingle,
                "Server=r1,r2;Database=ninlil;User=u;Password=hunter2"
            )
        );

        Assert.Contains("Load Balance=RoundRobin", strings.Replica);
        Assert.Equal(MySqlSingle, strings.Primary);
    }

    /// <summary>
    ///     An explicit balancing mode replaces the default for the replica host list.
    /// </summary>
    [Fact]
    public void MySql_ReplicaOptionLandsInTheString()
    {
        StorageOptions options = Options(
            StorageEngineEnum.MySql,
            MySqlSingle,
            "Server=r1,r2;Database=ninlil;User=u;Password=hunter2"
        );
        options.MySql.ReplicaLoadBalance = "LeastConnections";

        Assert.Contains(
            "Load Balance=LeastConnections",
            StorageConnectionStringComposer.Compose(options).Replica
        );
    }

    /// <summary>
    ///     A conflict between a configured replica mode and the driver string identifies both
    ///     values.
    /// </summary>
    [Fact]
    public void MySql_ReplicaOptionContradictingTheString_IsRefused()
    {
        StorageOptions options = Options(
            StorageEngineEnum.MySql,
            MySqlSingle,
            "Server=r1,r2;Database=ninlil;User=u;Password=hunter2;Load Balance=Random"
        );
        options.MySql.ReplicaLoadBalance = "RoundRobin";

        DatabaseStartupRefusedException refusal = Refused(options);

        Assert.Contains("RoundRobin", refusal.Message);
        Assert.Contains("Random", refusal.Message);
    }

    /// <summary>
    ///     A load-balancing mode outside the supported MySQL values prevents startup.
    /// </summary>
    [Fact]
    public void MySql_UnknownMode_IsRefused()
    {
        StorageOptions options = Options(StorageEngineEnum.MySql, MySqlSingle, "Server=r");
        options.MySql.ReplicaLoadBalance = "Fastest";

        Refused(options);
    }

    /// <summary>
    ///     Using the same database and server for both MySQL roles emits a warning.
    /// </summary>
    [Fact]
    public void MySql_ReplicaOnTheSameServerAndDatabase_WarnsOnly()
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(StorageEngineEnum.MySql, MySqlSingle, MySqlSingle)
        );

        Assert.Single(strings.Warnings);
    }

    // SQL Server

    /// <summary>
    ///     SQL Server replica connections request read-only routing even without an explicit
    ///     intent.
    /// </summary>
    [Fact]
    public void SqlServer_ReplicaAlwaysGetsReadOnlyIntent()
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(
                StorageEngineEnum.SqlServer,
                SqlServerSingle,
                "Server=listener;Database=ninlil;User Id=u;Password=hunter2;TrustServerCertificate=True"
            )
        );

        Assert.Contains("Application Intent=ReadOnly", strings.Replica);
        Assert.Equal(SqlServerSingle, strings.Primary);
    }

    /// <summary>
    ///     An existing read-write application intent is incompatible with replica use.
    /// </summary>
    [Fact]
    public void SqlServer_ReplicaStringWithReadWriteIntent_IsRefused()
    {
        StorageOptions options = Options(
            StorageEngineEnum.SqlServer,
            SqlServerSingle,
            "Server=listener;Database=ninlil;Password=hunter2;ApplicationIntent=ReadWrite"
        );

        Assert.Contains("ReadOnly", Refused(options).Message);
    }

    /// <summary>
    ///     Multi-subnet failover controls connection attempts for both SQL Server views.
    /// </summary>
    [Fact]
    public void SqlServer_MultiSubnetFailover_LandsInBothStrings()
    {
        StorageOptions options = Options(
            StorageEngineEnum.SqlServer,
            SqlServerSingle,
            "Server=listener;Database=ninlil;User Id=u;Password=hunter2"
        );
        options.SqlServer.MultiSubnetFailover = true;

        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(options);

        Assert.Contains("Multi Subnet Failover=True", strings.Primary);
        Assert.Contains("Multi Subnet Failover=True", strings.Replica);
    }

    /// <summary>
    ///     A contradictory SQL Server failover setting is surfaced instead of silently altering
    ///     the string.
    /// </summary>
    [Fact]
    public void SqlServer_MultiSubnetFailoverContradictingTheString_IsRefused()
    {
        StorageOptions options = Options(
            StorageEngineEnum.SqlServer,
            SqlServerSingle + ";MultiSubnetFailover=false"
        );
        options.SqlServer.MultiSubnetFailover = true;

        Refused(options);
    }

    /// <summary>
    ///     The SQL Server warning for a shared endpoint leaves the password out of its message.
    /// </summary>
    [Fact]
    public void SqlServer_ReplicaOnTheSameServerAndDatabase_WarnsOnly()
    {
        StorageConnectionStrings strings = StorageConnectionStringComposer.Compose(
            Options(StorageEngineEnum.SqlServer, SqlServerSingle, SqlServerSingle)
        );

        Assert.Single(strings.Warnings);
        Assert.DoesNotContain("hunter2", strings.Warnings[0]);
    }
}
