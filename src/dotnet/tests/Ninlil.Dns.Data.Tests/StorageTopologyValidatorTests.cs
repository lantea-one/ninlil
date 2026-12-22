using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Data.Abstractions.Options;
using Ninlil.Dns.Data.Abstractions.Topology;

// Define our namespace.
namespace Ninlil.Dns.Data.Tests;

/// <summary>
///     These tests cover <see cref="StorageTopologyValidator" />, the driver-independent checks on
///     the storage cluster settings. They call it directly with in-memory options; no database is
///     involved.
/// </summary>
public sealed class StorageTopologyValidatorTests
{
    private const string Secret = "Password=hunter2-secret";

    /// <summary>
    ///     Default storage options require no topology configuration or diagnostics.
    /// </summary>
    [Fact]
    public void Validate_WithDefaultOptions_ReturnsNoWarnings()
    {
        Assert.Empty(StorageTopologyValidator.Validate(new StorageOptions()));
    }

    /// <summary>
    ///     Engines without a separate replica URL reject that option without exposing its
    ///     password.
    /// </summary>
    [Theory]
    [InlineData(StorageEngineEnum.Sqlite)]
    [InlineData(StorageEngineEnum.MongoDb)]
    public void Validate_ReplicaConnectionStringOnAnEngineWithoutOne_IsRefusedWithoutTheSecret(
        StorageEngineEnum engine
    )
    {
        StorageOptions options = new() { Engine = engine };
        options.ReadReplica.ConnectionString = $"Host=replica;{Secret}";

        DatabaseStartupRefusedException refusal = Assert.Throws<DatabaseStartupRefusedException>(
            () =>
                StorageTopologyValidator.Validate(options)
        );

        Assert.Contains("Storage:ReadReplica:ConnectionString", refusal.Message);
        Assert.DoesNotContain("hunter2", refusal.Message);
        if (engine == StorageEngineEnum.MongoDb)
            Assert.Contains("Storage:MongoDb:ReadPreference", refusal.Message);
    }

    /// <summary>
    ///     The affinity window must outlast permitted replica lag when reads can switch to the
    ///     replica.
    /// </summary>
    [Theory]
    [InlineData(10, 10)]
    [InlineData(10, 11)]
    public void Validate_MaxLagNotBelowTheStickyWindow_IsRefused(int sticky, int maxLag)
    {
        StorageOptions options = new() { Engine = StorageEngineEnum.PostgreSql };
        options.ReadReplica.ConnectionString = "Host=replica";
        options.ReadReplica.StickyAfterWriteSeconds = sticky;
        options.ReadReplica.MaxLagSeconds = maxLag;

        DatabaseStartupRefusedException refusal = Assert.Throws<DatabaseStartupRefusedException>(
            () =>
                StorageTopologyValidator.Validate(options)
        );

        Assert.Contains("MaxLagSeconds", refusal.Message);
        Assert.Contains("StickyAfterWriteSeconds", refusal.Message);
    }

    /// <summary>
    ///     Without replica reads, there is no stale read for the affinity window to prevent.
    /// </summary>
    [Fact]
    public void Validate_MaxLagNotBelowTheStickyWindow_IsIgnoredWithoutAReplica()
    {
        StorageOptions options = new() { Engine = StorageEngineEnum.PostgreSql };
        options.ReadReplica.MaxLagSeconds = 30;

        Assert.Empty(StorageTopologyValidator.Validate(options));
    }

    /// <summary>
    ///     MongoDB secondary selection also activates the validation of lag against write
    ///     affinity.
    /// </summary>
    [Fact]
    public void Validate_MongoDbSecondaryReadPreferenceWithLagNotBelowTheWindow_IsRefused()
    {
        StorageOptions options = new() { Engine = StorageEngineEnum.MongoDb };
        options.MongoDb.ReadPreference = "SecondaryPreferred";
        options.ReadReplica.MaxLagSeconds = 10;

        Assert.Throws<DatabaseStartupRefusedException>(() =>
            StorageTopologyValidator.Validate(options)
        );
    }

    /// <summary>
    ///     A lag limit reaching the shortest cache refresh interval is refused for split routing.
    /// </summary>
    [Theory]
    [InlineData(59, true)]
    [InlineData(60, false)]
    [InlineData(300, false)]
    public void Validate_MaxLagReachingTheShortestCacheRefresh_IsRefused(int maxLag, bool accepted)
    {
        // The sticky window is larger than the lag, so only the cache rule can refuse.
        StorageOptions options = new() { Engine = StorageEngineEnum.PostgreSql };
        options.ReadReplica.ConnectionString = "Host=replica";
        options.ReadReplica.StickyAfterWriteSeconds = 600;
        options.ReadReplica.MaxLagSeconds = maxLag;

        if (accepted)
        {
            Assert.Empty(StorageTopologyValidator.Validate(options));
            return;
        }

        DatabaseStartupRefusedException refusal = Assert.Throws<DatabaseStartupRefusedException>(
            () =>
                StorageTopologyValidator.Validate(options)
        );
        Assert.Contains("Storage:ReadReplica:MaxLagSeconds", refusal.Message);
        Assert.Contains("60", refusal.Message);
    }

    /// <summary>
    ///     Without replica routing, the cache refresh limit does not constrain the configured
    ///     replica lag.
    /// </summary>
    [Fact]
    public void Validate_MaxLagReachingTheShortestCacheRefresh_IsIgnoredWithoutAReplica()
    {
        StorageOptions options = new() { Engine = StorageEngineEnum.PostgreSql };
        options.ReadReplica.StickyAfterWriteSeconds = 600;
        options.ReadReplica.MaxLagSeconds = 120;

        Assert.Empty(StorageTopologyValidator.Validate(options));
    }

    /// <summary>
    ///     The default storage configuration has no cluster settings to apply.
    /// </summary>
    [Fact]
    public void HasClusterSettings_WithDefaults_IsFalse()
    {
        Assert.False(StorageTopologyValidator.HasClusterSettings(new StorageOptions()));
    }

    /// <summary>
    ///     An explicit second endpoint activates topology handling without engine-specific
    ///     options.
    /// </summary>
    [Fact]
    public void HasClusterSettings_WithAReplicaConnectionString_IsTrue()
    {
        StorageOptions options = new() { Engine = StorageEngineEnum.PostgreSql };
        options.ReadReplica.ConnectionString = "Host=replica";

        Assert.True(StorageTopologyValidator.HasClusterSettings(options));
    }

    /// <summary>
    ///     Options from an inactive engine do not activate cluster handling for the selected
    ///     engine.
    /// </summary>
    [Theory]
    [InlineData(StorageEngineEnum.PostgreSql, true)]
    [InlineData(StorageEngineEnum.MySql, false)]
    public void HasClusterSettings_CountsOnlyTheSectionOfTheEngineInUse(
        StorageEngineEnum engine,
        bool expected
    )
    {
        StorageOptions options = new() { Engine = engine };
        options.PostgreSql.HostRecheckSeconds = 3;

        Assert.Equal(expected, StorageTopologyValidator.HasClusterSettings(options));
    }

    /// <summary>
    ///     Engine-specific MySQL, SQL Server and MongoDB settings can each activate topology
    ///     handling.
    /// </summary>
    [Fact]
    public void HasClusterSettings_ForEachEnginesOwnSetting_IsTrue()
    {
        StorageOptions mySql = new() { Engine = StorageEngineEnum.MySql };
        mySql.MySql.LoadBalance = "FailOver";
        StorageOptions sqlServer = new() { Engine = StorageEngineEnum.SqlServer };
        sqlServer.SqlServer.MultiSubnetFailover = true;
        StorageOptions mongo = new() { Engine = StorageEngineEnum.MongoDb };
        mongo.MongoDb.ReplicaSet = "rs0";

        Assert.True(StorageTopologyValidator.HasClusterSettings(mySql));
        Assert.True(StorageTopologyValidator.HasClusterSettings(sqlServer));
        Assert.True(StorageTopologyValidator.HasClusterSettings(mongo));
    }

    /// <summary>
    ///     Invalid affinity, lag and probe intervals prevent startup.
    /// </summary>
    [Theory]
    [InlineData(0, 5, 5)]
    [InlineData(10, -1, 5)]
    [InlineData(10, 5, 0)]
    public void Validate_OutOfRangeWindows_AreRefused(int sticky, int maxLag, int interval)
    {
        StorageOptions options = new();
        options.ReadReplica.StickyAfterWriteSeconds = sticky;
        options.ReadReplica.MaxLagSeconds = maxLag;
        options.ReadReplica.LagCheckIntervalSeconds = interval;

        Assert.Throws<DatabaseStartupRefusedException>(() =>
            StorageTopologyValidator.Validate(options)
        );
    }

    /// <summary>
    ///     Settings under every inactive engine section are diagnosed as warnings while startup
    ///     can continue.
    /// </summary>
    [Fact]
    public void Validate_SettingsOfAnotherEngine_AreWarningsNotRefusals()
    {
        StorageOptions options = new() { Engine = StorageEngineEnum.Sqlite };
        options.PostgreSql.HostRecheckSeconds = 3;
        options.MySql.LoadBalance = "FailOver";
        options.SqlServer.MultiSubnetFailover = true;
        options.MongoDb.ReplicaSet = "rs0";

        List<string> warnings = StorageTopologyValidator.Validate(options);

        Assert.Equal(4, warnings.Count);
        Assert.Contains(warnings, warning => warning.Contains("Storage:PostgreSql"));
        Assert.Contains(warnings, warning => warning.Contains("Storage:MySql"));
        Assert.Contains(warnings, warning => warning.Contains("Storage:SqlServer"));
        Assert.Contains(warnings, warning => warning.Contains("Storage:MongoDb"));
    }
}
