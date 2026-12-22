using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Cluster.Options;
using Ninlil.Dns.Server.ClusterSync.Settings;
using Ninlil.Dns.Server.Core.ClusterSync;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Presets;
using Ninlil.Dns.Server.RateLimiting;
using Ninlil.Web.ClusterSync;
using Ninlil.Web.Options;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers the settings cluster-sync wire end to end without a web host.
///     <see cref="ClusterConfigSyncSettingsRecorder" /> records a write against in-memory fakes and
///     captures the published event, then <see cref="SettingsClusterConfigSyncApplier" /> applies
///     that payload to a temporary configuration file standing in for the peer's. The tests assert
///     that lists, doubles, integers, booleans, strings, <see cref="TimeSpan" /> strings, enums and
///     <see langword="null" /> reach the peer file with their JSON types, that the file binds into
///     the real options classes, and that a payload in the old string-only shape still applies.
/// </summary>
public class SettingsClusterSyncRoundTripTests : IDisposable
{
    private readonly string peerFilePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-sync-roundtrip-{Guid.NewGuid():N}.json"
    );

    /// <inheritdoc />
    public void Dispose()
    {
        if (File.Exists(peerFilePath))
            File.Delete(peerFilePath);
    }

    /// <summary>
    ///     Checks the peer file retains JSON value types rather than stringifying numbers, arrays
    ///     or other settings.
    /// </summary>
    [Fact]
    public async Task RoundTrip_OfEveryJsonType_ArrivesInThePeerFileUnchanged()
    {
        string payload = await RecordAsync(
            DnsRateLimitOptions.SectionName,
            [
                new PresetConfigurationSetting(
                    DnsRateLimitOptions.SectionName,
                    "SubnetBypassCidrs",
                    new List<string> { "10.0.0.0/8", "fd00::/8" }
                ),
                new PresetConfigurationSetting(
                    DnsRateLimitOptions.SectionName,
                    "QueriesPerSecond",
                    2.5
                ),
                new PresetConfigurationSetting(DnsRateLimitOptions.SectionName, "BurstSize", 42),
                new PresetConfigurationSetting(DnsRateLimitOptions.SectionName, "Enable", true),
                new PresetConfigurationSetting(
                    DnsRateLimitOptions.SectionName,
                    "CleanupInterval",
                    TimeSpan.FromMinutes(2).ToString()
                ),
                new PresetConfigurationSetting(
                    DnsRateLimitOptions.SectionName,
                    "MaxTrackedClients",
                    DayOfWeek.Friday
                ),
                new PresetConfigurationSetting(
                    DnsRateLimitOptions.SectionName,
                    "SubnetSampleWindow",
                    null
                ),
            ]
        );

        await ApplyAsync(payload);

        JsonObject section = (JsonObject)
            JsonNode.Parse(await File.ReadAllTextAsync(peerFilePath))["DnsServer"]["RateLimiting"];
        Assert.Equal(
            ["10.0.0.0/8", "fd00::/8"],
            section["SubnetBypassCidrs"].AsArray().Select(node => node.GetValue<string>())
        );
        Assert.Equal(JsonValueKind.Number, section["QueriesPerSecond"].GetValueKind());
        Assert.Equal(2.5, section["QueriesPerSecond"].GetValue<double>());
        Assert.Equal(42, section["BurstSize"].GetValue<int>());
        Assert.Equal(JsonValueKind.True, section["Enable"].GetValueKind());
        Assert.Equal("00:02:00", section["CleanupInterval"].GetValue<string>());
        // An enum is serialized as its number by default; the binder reads either form.
        Assert.Equal(JsonValueKind.Number, section["MaxTrackedClients"].GetValueKind());
        Assert.True(section.ContainsKey("SubnetSampleWindow"));
        Assert.Null(section["SubnetSampleWindow"]);

        DnsRateLimitOptions bound = new ConfigurationBuilder()
            .AddJsonFile(peerFilePath)
            .Build()
            .GetSection(DnsRateLimitOptions.SectionName)
            .Get<DnsRateLimitOptions>();
        Assert.Equal(["10.0.0.0/8", "fd00::/8"], bound.SubnetBypassCidrs);
        Assert.Equal(2.5, bound.QueriesPerSecond);
        Assert.Equal(42, bound.BurstSize);
        Assert.True(bound.Enable);
        Assert.Equal(TimeSpan.FromMinutes(2), bound.CleanupInterval);
    }

    /// <summary>
    ///     Keeps serialized decimal punctuation culture-invariant and binds the numeric value on
    ///     the receiving peer.
    /// </summary>
    [Fact]
    public async Task RoundTrip_OfADoubleUnderAGermanCulture_StaysAnInvariantNumber()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");

        try
        {
            string payload = await RecordAsync(
                DnsRateLimitOptions.SectionName,
                [
                    new PresetConfigurationSetting(
                        DnsRateLimitOptions.SectionName,
                        "QueriesPerSecond",
                        2.5
                    ),
                ]
            );

            // The decimal comma of de-DE must not appear on the wire.
            Assert.DoesNotContain("2,5", payload);

            await ApplyAsync(payload);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }

        DnsRateLimitOptions bound = new ConfigurationBuilder()
            .AddJsonFile(peerFilePath)
            .Build()
            .GetSection(DnsRateLimitOptions.SectionName)
            .Get<DnsRateLimitOptions>();
        Assert.Equal(2.5, bound.QueriesPerSecond);
    }

    /// <summary>
    ///     Rebuilds HTTP proxy options from the transmitted address lists and enabled flag.
    /// </summary>
    [Fact]
    public async Task RoundTrip_OfReverseProxyLists_BindsIntoReverseProxyOptions()
    {
        string payload = await RecordAsync(
            ReverseProxyOptions.SectionName,
            [
                new PresetConfigurationSetting(
                    ReverseProxyOptions.SectionName,
                    "KnownProxies",
                    new List<string> { "192.0.2.1", "2001:db8::1" }
                ),
                new PresetConfigurationSetting(
                    ReverseProxyOptions.SectionName,
                    "KnownNetworks",
                    new List<string> { "198.51.100.0/24" }
                ),
                new PresetConfigurationSetting(ReverseProxyOptions.SectionName, "Enable", true),
                new PresetConfigurationSetting(
                    ReverseProxyOptions.SectionName,
                    "SharedSecret",
                    null
                ),
            ]
        );

        await ApplyAsync(payload);

        ReverseProxyOptions bound = new ConfigurationBuilder()
            .AddJsonFile(peerFilePath)
            .Build()
            .GetSection(ReverseProxyOptions.SectionName)
            .Get<ReverseProxyOptions>();
        Assert.Equal(["192.0.2.1", "2001:db8::1"], bound.KnownProxies);
        Assert.Equal(["198.51.100.0/24"], bound.KnownNetworks);
        Assert.True(bound.Enable);
        // A cleared secret is written as empty plaintext and empty encrypted keys, never as the
        // old plaintext.
        Assert.True(string.IsNullOrEmpty(bound.SharedSecret));
        Assert.True(string.IsNullOrEmpty(bound.SharedSecretEncrypted));
    }

    /// <summary>
    ///     Keeps accepting a legacy payload that represents typed settings as strings.
    /// </summary>
    [Fact]
    public async Task Apply_OfAnOldStringOnlyPayload_StillWritesTheValues()
    {
        string oldPayload = JsonSerializer.Serialize(
            new[]
            {
                new
                {
                    SectionPath = DnsRateLimitOptions.SectionName,
                    Key = "BurstSize",
                    Value = "42",
                },
                new
                {
                    SectionPath = DnsRateLimitOptions.SectionName,
                    Key = "Enable",
                    Value = "True",
                },
                new
                {
                    SectionPath = DnsRateLimitOptions.SectionName,
                    Key = "QueriesPerSecond",
                    Value = "2.5",
                },
                new
                {
                    SectionPath = DnsRateLimitOptions.SectionName,
                    Key = "CleanupInterval",
                    Value = "00:03:00",
                },
            }
        );

        await ApplyAsync(oldPayload);

        DnsRateLimitOptions bound = new ConfigurationBuilder()
            .AddJsonFile(peerFilePath)
            .Build()
            .GetSection(DnsRateLimitOptions.SectionName)
            .Get<DnsRateLimitOptions>();
        Assert.Equal(42, bound.BurstSize);
        Assert.True(bound.Enable);
        Assert.Equal(2.5, bound.QueriesPerSecond);
        Assert.Equal(TimeSpan.FromMinutes(3), bound.CleanupInterval);
    }

    /// <summary>
    ///     This method runs the recorder against in-memory fakes and returns the published
    ///     <c>SettingsJson</c> payload.
    /// </summary>
    private static async Task<string> RecordAsync(
        string sectionName,
        List<PresetConfigurationSetting> settings
    )
    {
        CapturingPublisher publisher = new();
        ClusterConfigSyncSettingsRecorder recorder = new(
            new FakeStateRepository(),
            new FakeUnitOfWork(),
            new FakeClusterOptionsMonitor(new ClusterOptions { NodeId = Guid.NewGuid() }),
            publisher
        );

        await recorder.RecordAndPublishAsync(sectionName, settings, CancellationToken.None);

        Assert.Equal(sectionName, publisher.Published.SectionName);
        return publisher.Published.SettingsJson;
    }

    /// <summary>This method applies a payload to the temporary peer file through the applier.</summary>
    private async Task ApplyAsync(string payloadJson)
    {
        SettingsClusterConfigSyncApplier applier = new(
            new FakeStateRepository(),
            new FakeUnitOfWork(),
            new RuntimeConfigurationOptions { ConfigurationFilePath = peerFilePath },
            new EphemeralDataProtectionProvider(),
            NullLogger<SettingsClusterConfigSyncApplier>.Instance
        );

        await applier.ApplyAsync(
            new ClusterConfigSyncEnvelope(
                SettingsClusterConfigSyncEntityType.EntityTypeName,
                "test-section",
                false,
                payloadJson,
                DateTimeOffset.UtcNow,
                Guid.NewGuid()
            ),
            CancellationToken.None
        );
    }

    /// <summary>This class captures the one event the recorder publishes.Internal so ConfigurationSecretReverseProxyTests reuses it.</summary>
    internal sealed class CapturingPublisher : IDnsServerEventPublisher
    {
        /// <summary>
        ///     Holds the outbound settings event for assertions about the transmitted payload.
        /// </summary>
        public ClusterConfigSettingsChangedEvent Published { get; private set; }

        /// <summary>
        ///     Retains the settings change event in the fixture without sending it over the
        ///     network.
        /// </summary>
        public void Publish(IDnsServerEvent domainEvent) =>
            Published = (ClusterConfigSettingsChangedEvent)domainEvent;
    }

    /// <summary>
    ///     Holds synchronization state by section for these tests and the reverse proxy secret tests.
    /// </summary>
    internal sealed class FakeStateRepository : IClusterSyncedSettingsStateRepository
    {
        private readonly List<ClusterSyncedSettingsStateEntity> rows = [];

        /// <summary>
        ///     Looks up the synchronization state associated with the requested section.
        /// </summary>
        public Task<ClusterSyncedSettingsStateEntity> FindBySectionNameAsync(
            string sectionName,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(rows.FirstOrDefault(row => row.SectionName == sectionName));

        /// <summary>Looks up the stored fixture state by identifier.</summary>
        public Task<ClusterSyncedSettingsStateEntity> GetByIdAsync(
            Guid id,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(rows.FirstOrDefault(row => row.Id == id));

        /// <summary>
        ///     Returns a copy of all stored state rows because this fixture does not use
        ///     predicate-based reads.
        /// </summary>
        public Task<IReadOnlyList<ClusterSyncedSettingsStateEntity>> ListAsync(
            Expression<Func<ClusterSyncedSettingsStateEntity, bool>> predicate = null,
            CancellationToken stoppingToken = default
        ) => Task.FromResult<IReadOnlyList<ClusterSyncedSettingsStateEntity>>([.. rows]);

        /// <summary>Adds the synchronization state directly to the fixture store.</summary>
        public Task AddAsync(
            ClusterSyncedSettingsStateEntity entity,
            CancellationToken stoppingToken = default
        )
        {
            rows.Add(entity);
            return Task.CompletedTask;
        }

        /// <summary>
        ///     Performs no separate write because callers already modify the stored row reference.
        /// </summary>
        public void Update(ClusterSyncedSettingsStateEntity entity) { }

        /// <summary>Removes the supplied synchronization state from the fixture store.</summary>
        public void Remove(ClusterSyncedSettingsStateEntity entity) => rows.Remove(entity);
    }

    /// <summary>
    ///     Satisfies the unit-of-work contract for in-memory settings state, including reverse proxy tests.
    /// </summary>
    internal sealed class FakeUnitOfWork : IUnitOfWork
    {
        /// <summary>
        ///     Completes the save contract because the in-memory repository mutates its data
        ///     immediately.
        /// </summary>
        public Task<int> SaveChangesAsync(CancellationToken stoppingToken = default) =>
            Task.FromResult(0);
    }

    /// <summary>
    ///     Supplies a fixed cluster configuration to the settings and reverse proxy secret fixtures.
    /// </summary>
    internal sealed class FakeClusterOptionsMonitor(ClusterOptions value)
        : IOptionsMonitor<ClusterOptions>
    {
        /// <summary>
        ///     Supplies stable cluster options for the receiving or sending fixture.
        /// </summary>
        public ClusterOptions CurrentValue => value;

        /// <summary>Returns the same fixture options regardless of the requested name.</summary>
        public ClusterOptions Get(string name) => value;

        /// <summary>
        ///     Returns no subscription because the fixture never reloads cluster options.
        /// </summary>
        public IDisposable OnChange(Action<ClusterOptions, string> listener) => null;
    }
}
