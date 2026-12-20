using System.Net;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dhcp.Common.Enum;
using Ninlil.Dhcp.Common.Statistics;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Statistics.Extension;

// Define our namespace.
namespace Ninlil.Dns.Server.Statistics.Tests;

/// <summary>Exercises DHCP rollups through the registered writer with a controlled clock and fake storage.</summary>
public sealed class DhcpStatisticsWriterTests
{
    private static readonly DateTimeOffset now = new(2026, 1, 2, 3, 4, 20, TimeSpan.Zero);
    private static readonly DateTimeOffset minute = new(2026, 1, 2, 3, 4, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset hour = new(2026, 1, 2, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid nodeId = Guid.NewGuid();
    private static readonly Guid scopeId = Guid.NewGuid();
    private static readonly string scopeMetric = $"leases.active.scope.{scopeId:D}";

    /// <summary>A slow DNS write can cross an hour before the writer drains DHCP messages.</summary>
    [Fact]
    public async Task FlushAsync_WhenDnsWriteCrossesAnHour_UsesTheDhcpDrainTime()
    {
        Capture capture = new();
        capture.OnDnsWrite = () =>
        {
            capture.UtcNow = now.AddHours(1);
            capture.Counters.RecordV4(Dhcpv4MessageTypeEnum.Discover, null);
        };
        await using ServiceProvider services = Build(capture);
        services
            .GetRequiredService<DnsStatisticsAccumulator>()
            .Record(
                new(
                    now,
                    DnsTransportProtocolEnum.Udp,
                    IPAddress.Loopback,
                    "example.test",
                    DnsResourceRecordTypeEnum.A,
                    DnsResponseCodeEnum.NoError,
                    1
                ),
                QueryLogPrivacyLevelEnum.FullyAnonymous
            );
        await services.GetRequiredService<StatisticsWriter>().FlushAsync();
        Assert.Equal(
            [minute.AddHours(1), hour.AddHours(1)],
            capture
                .Increments.Where(row => row.Name == "received.DISCOVER")
                .OrderBy(row => row.BucketSeconds)
                .Select(row => row.TimestampUtc)
        );
    }

    /// <summary>One flush writes each message count once to each resolution and drains it.</summary>
    [Fact]
    public async Task FlushAsync_AfterLocalMessages_AddsReceivedSentAndNoReply()
    {
        Capture capture = new();
        capture.Counters.RecordV4(Dhcpv4MessageTypeEnum.Discover, Dhcpv4MessageTypeEnum.Offer);
        capture.Counters.RecordV4(Dhcpv4MessageTypeEnum.Discover, Dhcpv4MessageTypeEnum.Offer);
        capture.Counters.RecordV4(Dhcpv4MessageTypeEnum.Discover, null);
        await using ServiceProvider services = Build(capture);
        StatisticsWriter writer = services.GetRequiredService<StatisticsWriter>();
        await writer.FlushAsync();
        await writer.FlushAsync();
        AssertIncrements(capture, "dhcp-v4", "received.DISCOVER", 3);
        AssertIncrements(capture, "dhcp-v4", "sent.OFFER", 2);
        AssertIncrements(capture, "dhcp-v4", "sent.NONE", 1);
    }

    /// <summary>Relay counters are written independently of the current configured mode.</summary>
    [Fact]
    public async Task FlushAsync_WithRelayCounts_AddsForwardedAndDroppedCounts()
    {
        Capture capture = new();
        for (int i = 0; i < 4; i++)
        {
            capture.Counters.RecordV6Relay(DhcpRelayCountEnum.RequestForwarded);
            capture.Counters.RecordV6Relay(DhcpRelayCountEnum.ReplyForwarded);
        }
        capture.Counters.RecordV6Relay(DhcpRelayCountEnum.Dropped);
        await using ServiceProvider services = Build(capture);
        await services.GetRequiredService<StatisticsWriter>().FlushAsync();
        AssertIncrements(capture, "dhcp-v6", "relay.request.forwarded", 4);
        AssertIncrements(capture, "dhcp-v6", "relay.reply.forwarded", 4);
        AssertIncrements(capture, "dhcp-v6", "relay.dropped", 1);
    }

    /// <summary>Only a local protocol samples leases, with the total and scope gauges at both resolutions.</summary>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    public async Task FlushAsync_WithLeases_SamplesOnlyForLocalMode(
        bool enabled,
        bool relay,
        bool local
    )
    {
        Capture capture = new() { Leases = [new(scopeId, InternetProtocolVersionEnum.IPv4, 5)] };
        await using ServiceProvider services = Build(capture, new(enabled, relay, false, false));
        await services.GetRequiredService<StatisticsWriter>().FlushAsync();
        Assert.Equal(local ? 1 : 0, capture.LeaseReads);
        if (!local)
        {
            Assert.Empty(capture.Samples);
            Assert.Empty(capture.Increments);
            return;
        }

        Assert.Equal(4, capture.Samples.Count);
        AssertSamples(capture, "leases.active", 5);
        AssertSamples(capture, scopeMetric, 5);
    }

    /// <summary>An hourly scope survives a restart and is reset when its last lease expires.</summary>
    [Fact]
    public async Task FlushAsync_WithNoLeasesForAnExistingGauge_ReplacesItWithZero()
    {
        Capture capture = new() { Previous = [new(scopeMetric, hour, 5)] };
        await using ServiceProvider services = Build(capture, new(true, false, false, false));
        await services.GetRequiredService<StatisticsWriter>().FlushAsync();
        Assert.Equal(4, capture.Samples.Count);
        AssertSamples(capture, "leases.active", 0);
        AssertSamples(capture, scopeMetric, 0);
    }

    /// <summary>Statistics disabled at startup does not register a worker to sample or drain DHCP.</summary>
    [Fact]
    public async Task Register_WithStatisticsDisabled_DoesNotResolveWriter()
    {
        Capture capture = new();
        await using ServiceProvider services = Build(
            capture,
            new(true, false, true, true),
            enabled: false
        );
        Assert.Null(services.GetService<StatisticsWriter>());
    }

    /// <summary>A failed counter batch is never replayed, and the separate lease sample still runs.</summary>
    [Fact]
    public async Task FlushAsync_WhenCounterStorageFails_StillWritesGaugesWithoutReplayingCounts()
    {
        Capture capture = new() { FailCounterWrite = true };
        capture.Counters.RecordV4(Dhcpv4MessageTypeEnum.Discover, null);
        await using ServiceProvider services = Build(capture, new(true, false, false, false));
        StatisticsWriter writer = services.GetRequiredService<StatisticsWriter>();
        await writer.FlushAsync();
        await writer.FlushAsync();

        Assert.Equal(1, capture.CounterWrites);
        Assert.Equal(2, capture.LeaseReads);
        Assert.Equal(4, capture.Samples.Count);
    }

    private static void AssertIncrements(
        Capture capture,
        string category,
        string name,
        long value
    ) =>
        Assert.Equal(
            [
                new(nodeId, category, name, 60, minute, value),
                new(nodeId, category, name, 3600, hour, value),
            ],
            capture
                .Increments.Where(row => row.Category == category && row.Name == name)
                .OrderBy(row => row.BucketSeconds)
        );

    private static void AssertSamples(Capture capture, string name, long value) =>
        Assert.Equal(
            [
                new(nodeId, "dhcp-v4", name, 60, minute, value),
                new(nodeId, "dhcp-v4", name, 3600, hour, value),
            ],
            capture.Samples.Where(row => row.Name == name).OrderBy(row => row.BucketSeconds)
        );

    private static ServiceProvider Build(
        Capture capture,
        DhcpProtocolModeResolver mode = null,
        bool enabled = true
    ) =>
        new ServiceCollection()
            .AddLogging()
            .AddSingleton<IStatisticsNodeIdentity>(new StatisticsNodeIdentity(nodeId))
            .AddSingleton<TimeProvider>(new TestClock(capture))
            .AddSingleton<IDhcpMessageCounters>(capture.Counters)
            .AddSingleton(mode ?? new(false, false, false, false))
            .AddSingleton(capture.CreateProxy<ILeaseRepository>())
            .AddSingleton(capture.CreateProxy<IMetricRepository>())
            .AddSingleton(capture.CreateProxy<IDnsQueryTopItemRepository>())
            .AddNinlilDnsServerStatistics(
                new ConfigurationBuilder()
                    .AddInMemoryCollection(
                        new Dictionary<string, string>
                        {
                            ["Statistics:Enable"] = enabled.ToString(),
                        }
                    )
                    .Build()
            )
            .BuildServiceProvider();

    /// <summary>Keeps both bucket boundaries deterministic.</summary>
    private sealed class TestClock(Capture capture) : TimeProvider
    {
        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => capture.UtcNow;
    }

    /// <summary>Records repository writes and supplies lease counts and existing metric keys.</summary>
    public class Capture : DispatchProxy
    {
        private Capture owner;

        /// <summary>Controls the time seen by the writer between storage operations.</summary>
        public DateTimeOffset UtcNow { get; set; } = now;

        /// <summary>Simulates activity while DNS storage is busy.</summary>
        public Action OnDnsWrite { get; set; }

        /// <summary>The same counters used by a DHCP handler.</summary>
        public DhcpMessageCounters Counters { get; } = new();

        /// <summary>The database's current lease counts.</summary>
        public IReadOnlyList<ActiveLeaseCount> Leases { get; init; } = [];

        /// <summary>The database's existing hourly gauges.</summary>
        public IReadOnlyList<MetricSeriesPoint> Previous { get; init; } = [];

        /// <summary>The counters written across all flushes.</summary>
        public List<MetricIncrement> Increments { get; } = [];

        /// <summary>The gauge samples written across all flushes.</summary>
        public List<MetricSample> Samples { get; } = [];

        /// <summary>Reports a storage error when an additive batch reaches the fake.</summary>
        public bool FailCounterWrite { get; init; }

        /// <summary>Counts attempted additive writes.</summary>
        public int CounterWrites { get; private set; }

        /// <summary>Counts calls that read active lease totals.</summary>
        public int LeaseReads { get; private set; }

        /// <summary>Creates a repository backed by this capture.</summary>
        public T CreateProxy<T>()
            where T : class
        {
            T proxy = Create<T, Capture>();
            ((Capture)(object)proxy).owner = this;
            return proxy;
        }

        /// <inheritdoc />
        protected override object Invoke(MethodInfo method, object[] args)
        {
            switch (method.Name)
            {
                case nameof(ILeaseRepository.CountActiveByScopeAsync):
                    owner.LeaseReads++;
                    return Task.FromResult(owner.Leases);
                case nameof(IMetricRepository.AddAsync):
                    owner.CounterWrites++;
                    if (owner.FailCounterWrite)
                        throw new InvalidOperationException("Storage unavailable.");

                    IReadOnlyCollection<MetricIncrement> rows =
                        (IReadOnlyCollection<MetricIncrement>)args[0];
                    if (rows.Any(row => row.Category == "dns"))
                        owner.OnDnsWrite?.Invoke();
                    owner.Increments.AddRange(rows);
                    return Task.CompletedTask;
                case nameof(IMetricRepository.SetAsync):
                    owner.Samples.AddRange((IReadOnlyCollection<MetricSample>)args[0]);
                    return Task.CompletedTask;
                case nameof(IMetricRepository.ListSeriesAsync):
                    Assert.Equal("dhcp-v4", (string)args[0]);
                    Assert.Equal("leases.active.scope.", (string)args[1]);
                    Assert.Equal(3600, (int)args[2]);
                    Assert.Equal(hour, (DateTimeOffset)args[3]);
                    Assert.Equal(hour.AddHours(1), (DateTimeOffset)args[4]);
                    Assert.Equal(nodeId, (Guid?)args[5]);
                    return Task.FromResult(owner.Previous);
                case nameof(IMetricRepository.DeleteOlderThanAsync):
                    return Task.FromResult(0L);
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }
}
