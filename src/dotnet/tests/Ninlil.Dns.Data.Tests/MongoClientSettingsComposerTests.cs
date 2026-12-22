using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Data.Abstractions.Options;
using Ninlil.Dns.Data.Abstractions.Topology;
using Ninlil.Dns.Data.MongoDb.Topology;

// Define our namespace.
namespace Ninlil.Dns.Data.Tests;

/// <summary>
///     These tests cover <see cref="MongoClientSettingsComposer" />. They compose MongoDB URLs in
///     memory and read the result back with <see cref="MongoUrl" />; no server is contacted.
/// </summary>
public sealed class MongoClientSettingsComposerTests
{
    private const string Standalone = "mongodb://u:hunter2@host1:27017/ninlil";
    private const string ReplicaSetUrl =
        "mongodb://u:hunter2@h1:27017,h2:27017,h3:27017/ninlil?replicaSet=rs0";

    private static StorageOptions Options(string url) =>
        new() { Engine = StorageEngineEnum.MongoDb, ConnectionString = url };

    private static DatabaseStartupRefusedException Refused(StorageOptions options)
    {
        DatabaseStartupRefusedException refusal = Assert.Throws<DatabaseStartupRefusedException>(
            () =>
                MongoClientSettingsComposer.Compose(options)
        );
        Assert.DoesNotContain("hunter2", refusal.Message);
        return refusal;
    }

    /// <summary>
    ///     A standalone URL needs no synthesized replica connection or warnings under default
    ///     options.
    /// </summary>
    [Fact]
    public void Compose_WithNoSettingAndNoReplicaSet_ReturnsTheUrlUnchanged()
    {
        StorageConnectionStrings strings = MongoClientSettingsComposer.Compose(Options(Standalone));

        Assert.Equal(Standalone, strings.Primary);
        Assert.Null(strings.Replica);
        Assert.Empty(strings.Warnings);
    }

    /// <summary>
    ///     Enabling replica-set mode through settings adds the set name and durable write defaults
    ///     to a standalone URL.
    /// </summary>
    [Fact]
    public void Compose_ReplicaSetOptionOnAStandaloneUrl_IsAppliedWithMajorityAndJournal()
    {
        StorageOptions options = Options(Standalone);
        options.MongoDb.ReplicaSet = "rs0";

        MongoUrl url = MongoUrl.Create(MongoClientSettingsComposer.Compose(options).Primary);

        Assert.Equal("rs0", url.ReplicaSetName);
        Assert.Equal(WriteConcern.WMode.Majority, url.W);
        Assert.True(url.Journal);
    }

    /// <summary>
    ///     The URL's replica-set name activates majority and journaling defaults while preserving
    ///     its three servers.
    /// </summary>
    [Fact]
    public void Compose_ReplicaSetNamedByTheUrl_GetsMajorityByDefault()
    {
        MongoUrl url = MongoUrl.Create(
            MongoClientSettingsComposer.Compose(Options(ReplicaSetUrl)).Primary
        );

        Assert.Equal(WriteConcern.WMode.Majority, url.W);
        Assert.True(url.Journal);
        Assert.Equal(3, url.Servers.Count());
    }

    /// <summary>
    ///     The write concern aliases map to the driver values, with journaling controlled
    ///     separately.
    /// </summary>
    [Theory]
    [InlineData("Majority", "majority")]
    [InlineData("Acknowledged", "1")]
    [InlineData("W2", "2")]
    [InlineData("w9", "9")]
    public void Compose_WriteConcernOption_LandsInTheUrl(string setting, string expected)
    {
        StorageOptions options = Options(Standalone);
        options.MongoDb.WriteConcern = setting;
        options.MongoDb.Journal = false;

        MongoUrl url = MongoUrl.Create(MongoClientSettingsComposer.Compose(options).Primary);

        Assert.Equal(expected, url.W.ToString().ToLowerInvariant());
        Assert.False(url.Journal);
    }

    /// <summary>
    ///     Unsupported write concern names and acknowledgment counts fail with a setting-specific
    ///     error.
    /// </summary>
    [Theory]
    [InlineData("W1")]
    [InlineData("W10")]
    [InlineData("Everyone")]
    public void Compose_UnknownWriteConcern_IsRefused(string setting)
    {
        StorageOptions options = Options(Standalone);
        options.MongoDb.WriteConcern = setting;

        Assert.Contains("WriteConcern", Refused(options).Message);
    }

    /// <summary>
    ///     Conflicting replica-set and write concern declarations identify both inputs for
    ///     diagnosis.
    /// </summary>
    [Fact]
    public void Compose_OptionsThatContradictTheUrl_AreRefusedNamingBothValues()
    {
        StorageOptions replicaSet = Options(ReplicaSetUrl);
        replicaSet.MongoDb.ReplicaSet = "other";
        DatabaseStartupRefusedException one = Refused(replicaSet);
        Assert.Contains("other", one.Message);
        Assert.Contains("rs0", one.Message);

        StorageOptions writeConcern = Options(Standalone + "?w=2");
        writeConcern.MongoDb.WriteConcern = "Majority";
        DatabaseStartupRefusedException two = Refused(writeConcern);
        Assert.Contains("majority", two.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2", two.Message);

        StorageOptions journal = Options(Standalone + "?journal=false");
        journal.MongoDb.Journal = true;
        Refused(journal);

        StorageOptions preference = Options(Standalone + "?readPreference=primaryPreferred");
        preference.MongoDb.ReadPreference = "Nearest";
        Refused(preference);
    }

    /// <summary>
    ///     Matching write concern and replica-set values can be supplied in both configuration
    ///     sources.
    /// </summary>
    [Fact]
    public void Compose_OptionsThatMatchTheUrl_AreAccepted()
    {
        StorageOptions options = Options(ReplicaSetUrl + "&w=majority&journal=true");
        options.MongoDb.ReplicaSet = "rs0";
        options.MongoDb.WriteConcern = "Majority";
        options.MongoDb.Journal = true;

        Assert.Equal(
            ReplicaSetUrl + "&w=majority&journal=true",
            MongoClientSettingsComposer.Compose(options).Primary
        );
    }

    /// <summary>
    ///     The read router needs no replica preference when the setting permits only primary
    ///     reads.
    /// </summary>
    [Fact]
    public void ComposeReplicaReadPreference_WithoutASetting_OrPrimary_IsNull()
    {
        StorageOptions options = Options(Standalone);
        Assert.Null(MongoClientSettingsComposer.ComposeReplicaReadPreference(options));

        options.MongoDb.ReadPreference = "primary";
        Assert.Null(MongoClientSettingsComposer.ComposeReplicaReadPreference(options));
    }

    /// <summary>
    ///     The replica preference retains both secondary selection mode and its maximum staleness.
    /// </summary>
    [Fact]
    public void ComposeReplicaReadPreference_WithModeAndStaleness_CarriesBoth()
    {
        StorageOptions options = Options(ReplicaSetUrl);
        options.MongoDb.ReadPreference = "SecondaryPreferred";
        options.MongoDb.MaxStalenessSeconds = 120;

        ReadPreference preference = MongoClientSettingsComposer.ComposeReplicaReadPreference(
            options
        );

        Assert.Equal(ReadPreferenceMode.SecondaryPreferred, preference.ReadPreferenceMode);
        Assert.Equal(TimeSpan.FromSeconds(120), preference.MaxStaleness);
    }

    /// <summary>
    ///     Unsupported read modes and staleness below the driver minimum identify the relevant
    ///     setting.
    /// </summary>
    [Fact]
    public void Compose_UnknownReadPreference_OrStalenessBelowTheDriverMinimum_IsRefused()
    {
        StorageOptions mode = Options(ReplicaSetUrl);
        mode.MongoDb.ReadPreference = "Anywhere";
        Assert.Contains("ReadPreference", Refused(mode).Message);

        StorageOptions staleness = Options(ReplicaSetUrl);
        staleness.MongoDb.ReadPreference = "Secondary";
        staleness.MongoDb.MaxStalenessSeconds = 30;
        Assert.Contains("MaxStalenessSeconds", Refused(staleness).Message);
    }

    /// <summary>
    ///     A comma-delimited mode cannot be interpreted as a single MongoDB read preference.
    /// </summary>
    [Fact]
    public void Compose_WithACommaListReadPreference_IsRefused()
    {
        // A comma list of names parses as the OR of the members, so "Primary,PrimaryPreferred"
        // would read as PrimaryPreferred; every list must be refused, not only those whose OR is
        // undefined.
        foreach (
            string mode in new[]
            {
                "1,2",
                "Secondary,Nearest",
                "Primary,PrimaryPreferred",
                "Primary,Primary",
            }
        )
        {
            StorageOptions options = Options(ReplicaSetUrl);
            options.MongoDb.ReadPreference = mode;

            Assert.Contains("ReadPreference", Refused(options).Message);
        }

        StorageOptions accepted = Options(ReplicaSetUrl);
        accepted.MongoDb.ReadPreference = "secondarypreferred";

        Assert.Equal(
            ReadPreferenceMode.SecondaryPreferred,
            MongoClientSettingsComposer.ComposeReplicaReadPreference(accepted).ReadPreferenceMode
        );
    }

    /// <summary>
    ///     A staleness limit has no effect on primary reads and produces one warning.
    /// </summary>
    [Fact]
    public void Compose_StalenessWithPrimaryReadPreference_WarnsOnly()
    {
        StorageOptions options = Options(ReplicaSetUrl);
        options.MongoDb.MaxStalenessSeconds = 120;

        Assert.Single(MongoClientSettingsComposer.Compose(options).Warnings);
    }

    /// <summary>
    ///     A malformed MongoDB URL is rejected without exposing the embedded connection secret.
    /// </summary>
    [Fact]
    public void Compose_UnparseableUrl_IsRefusedWithoutTheUrl()
    {
        Refused(Options("not-a-mongo-url-hunter2"));
    }
}
