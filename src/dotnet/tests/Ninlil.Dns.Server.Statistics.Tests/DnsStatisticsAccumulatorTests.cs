using System.Net;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.QueryLog;

// Define our namespace.
namespace Ninlil.Dns.Server.Statistics.Tests;

/// <summary>
///     Exercises the local subscriber and accumulator with synthetic DNS answers, including
///     publication of another answer while a worker drains a batch.
/// </summary>
public sealed class DnsStatisticsAccumulatorTests
{
    private static readonly DateTimeOffset Hour = new(2026, 9, 24, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    ///     Checks that answered events populate the total, cached and blocked counters and
    ///     blocked-domain ranking.
    /// </summary>
    [Fact]
    public async Task Drain_AfterTenAnswers_RecordsTotalsAndBlockedDomain()
    {
        DnsStatisticsAccumulator accumulator = new(Options.Create(new StatisticsOptions()));
        for (int index = 0; index < 10; index++)
            accumulator.Record(
                Answer() with
                {
                    AnswerSource =
                        index < 3 ? DnsAnswerSourceEnum.Blocked : DnsAnswerSourceEnum.Cache,
                },
                QueryLogPrivacyLevelEnum.Full
            );

        DnsStatisticsBatch batch = await accumulator.DrainAsync();
        foreach (int bucket in new[] { 60, 3600 })
        {
            Assert.Equal(10, Counter(batch, "queries.total", bucket));
            Assert.Equal(3, Counter(batch, "queries.blocked", bucket));
            Assert.Equal(7, Counter(batch, "queries.cached", bucket));
        }

        Assert.Equal(3, Top(batch, DnsQueryTopKindEnum.BlockedDomain, "example.test"));
    }

    /// <summary>
    ///     Checks that hourly buckets retain the query mix while minute buckets retain aggregate error
    ///     counts.
    /// </summary>
    [Fact]
    public async Task Drain_MixedQueryTypesAndRcodes_WritesMixOnlyToHour()
    {
        DnsStatisticsAccumulator accumulator = new(Options.Create(new StatisticsOptions()));
        accumulator.Record(
            Answer() with
            {
                QueriedType = DnsResourceRecordTypeEnum.Aaaa,
            },
            QueryLogPrivacyLevelEnum.Full
        );
        accumulator.Record(
            Answer() with
            {
                QueriedType = DnsResourceRecordTypeEnum.Aaaa,
                ResponseCode = DnsResponseCodeEnum.NxDomain,
            },
            QueryLogPrivacyLevelEnum.Full
        );
        accumulator.Record(
            Answer() with
            {
                QueriedType = DnsResourceRecordTypeEnum.MX,
                ResponseCode = DnsResponseCodeEnum.ServerFailure,
            },
            QueryLogPrivacyLevelEnum.Full
        );
        accumulator.Record(
            Answer() with
            {
                QueriedType = (DnsResourceRecordTypeEnum)65000,
            },
            QueryLogPrivacyLevelEnum.Full
        );

        DnsStatisticsBatch batch = await accumulator.DrainAsync();
        Assert.Equal(2, Counter(batch, "qtype.AAAA", 3600));
        Assert.Equal(1, Counter(batch, "qtype.MX", 3600));
        Assert.Equal(1, Counter(batch, "qtype.OTHER", 3600));
        Assert.Equal(1, Counter(batch, "rcode.NXDOMAIN", 3600));
        Assert.Equal(1, Counter(batch, "rcode.SERVFAIL", 3600));
        Assert.Equal(1, Counter(batch, "queries.nxdomain", 60));
        Assert.Equal(1, Counter(batch, "queries.servfail", 60));
        Assert.DoesNotContain(
            batch.Metrics,
            row =>
                row.BucketSeconds == 60 && row.Name.StartsWith("qtype.", StringComparison.Ordinal)
        );
    }

    /// <summary>
    ///     Checks that the two forwarded answers contribute their latency to the upstream and overall
    ///     sums.
    /// </summary>
    [Fact]
    public async Task Drain_TwoForwardedAnswers_SumsElapsedMicroseconds()
    {
        DnsStatisticsAccumulator accumulator = new(Options.Create(new StatisticsOptions()));
        foreach (int microseconds in new[] { 1000, 3000 })
            accumulator.Record(
                Answer() with
                {
                    Upstream = "quad",
                    ElapsedMicroseconds = microseconds,
                    AnswerSource = DnsAnswerSourceEnum.Forwarder,
                },
                QueryLogPrivacyLevelEnum.DomainRedacted
            );

        DnsStatisticsBatch batch = await accumulator.DrainAsync();
        foreach (int bucket in new[] { 60, 3600 })
        {
            Assert.Equal(4000, Counter(batch, "upstream.quad.latency.sum.us", bucket));
            Assert.Equal(2, Counter(batch, "upstream.quad.count", bucket));
            Assert.Equal(4000, Counter(batch, "latency.sum.us", bucket));
            Assert.Equal(2, Counter(batch, "latency.count", bucket));
        }
    }

    /// <summary>
    ///     Checks that a new domain beyond the hourly key limit contributes to overflow across flushes.
    /// </summary>
    [Fact]
    public async Task Drain_ThirdDomainInHourAcrossFlushes_CountsItInOverflow()
    {
        DnsStatisticsAccumulator accumulator = new(
            Options.Create(new StatisticsOptions { MaxKeysPerHour = 2 })
        );
        accumulator.Record(
            Answer() with
            {
                QueriedName = "one.test",
            },
            QueryLogPrivacyLevelEnum.Full
        );
        accumulator.Record(
            Answer() with
            {
                QueriedName = "two.test",
            },
            QueryLogPrivacyLevelEnum.Full
        );
        _ = await accumulator.DrainAsync();
        accumulator.Record(
            Answer() with
            {
                QueriedName = "three.test",
            },
            QueryLogPrivacyLevelEnum.Full
        );
        accumulator.Record(
            Answer() with
            {
                QueriedName = "two.test",
            },
            QueryLogPrivacyLevelEnum.Full
        );

        DnsStatisticsBatch batch = await accumulator.DrainAsync();
        Assert.Equal(
            1,
            Top(batch, DnsQueryTopKindEnum.Domain, StatisticsDimensions.TopOverflowKey)
        );
        Assert.Equal(1, Top(batch, DnsQueryTopKindEnum.Domain, "two.test"));
        Assert.DoesNotContain(batch.TopItems, row => row.Key == "three.test");
    }

    /// <summary>Checks that each privacy mode retains only its permitted ranking keys.</summary>
    [Theory]
    [InlineData(QueryLogPrivacyLevelEnum.Full, "192.0.2.10", true)]
    [InlineData(QueryLogPrivacyLevelEnum.DomainRedacted, "192.0.2.10", false)]
    [InlineData(QueryLogPrivacyLevelEnum.ClientAnonymized, "192.0.2.0", false)]
    [InlineData(QueryLogPrivacyLevelEnum.FullyAnonymous, null, false)]
    public async Task Drain_AtEachPrivacyLevel_KeepsOnlyPermittedKeys(
        QueryLogPrivacyLevelEnum level,
        string clientKey,
        bool keepDomain
    )
    {
        DnsStatisticsAccumulator accumulator = new(Options.Create(new StatisticsOptions()));
        DnsStatisticsSubscriber subscriber = new(accumulator, new PrivacyOptions(level));
        await subscriber.HandleAsync(
            Answer() with
            {
                AnswerSource = DnsAnswerSourceEnum.Blocked,
            },
            CancellationToken.None
        );

        DnsStatisticsBatch batch = await accumulator.DrainAsync();
        Assert.Equal(1, Counter(batch, "queries.total", 60));
        Assert.Equal(keepDomain, batch.TopItems.Any(row => row.Kind == DnsQueryTopKindEnum.Domain));
        Assert.Equal(
            keepDomain,
            batch.TopItems.Any(row => row.Kind == DnsQueryTopKindEnum.BlockedDomain)
        );
        Assert.Equal(
            clientKey,
            batch.TopItems.SingleOrDefault(row => row.Kind == DnsQueryTopKindEnum.Client).Key
        );
    }

    /// <summary>
    ///     Checks that a late answer updates its original time buckets after the clock moves into the
    ///     next hour.
    /// </summary>
    [Fact]
    public async Task Drain_AfterHourRolls_LateAnswerRemainsInItsOriginalBuckets()
    {
        DnsStatisticsAccumulator accumulator = new(Options.Create(new StatisticsOptions()));
        accumulator.Record(
            Answer() with
            {
                OccurredAtUtc = Hour.AddHours(1),
            },
            QueryLogPrivacyLevelEnum.Full
        );
        accumulator.Record(
            Answer() with
            {
                OccurredAtUtc = Hour.AddMinutes(59).AddSeconds(59),
            },
            QueryLogPrivacyLevelEnum.Full
        );

        DnsStatisticsBatch batch = await accumulator.DrainAsync();
        Assert.Equal(
            new[] { Hour.AddMinutes(59), Hour.AddHours(1) },
            batch
                .Metrics.Where(row => row is { Name: "queries.total", BucketSeconds: 60 })
                .Select(row => row.BucketUtc)
                .Order()
                .ToArray()
        );
        Assert.Equal(
            new[] { Hour, Hour.AddHours(1) },
            batch
                .Metrics.Where(row => row is { Name: "queries.total", BucketSeconds: 3600 })
                .Select(row => row.BucketUtc)
                .Order()
                .ToArray()
        );
    }

    /// <summary>
    ///     Checks that concurrent recording and draining place each answer in exactly one batch.
    /// </summary>
    [Fact]
    public async Task Drain_RacingAnswerDelivery_EachAnswerBelongsToOneBatch()
    {
        DnsStatisticsAccumulator accumulator = new(Options.Create(new StatisticsOptions()));
        Task producer = Task.WhenAll(
            Enumerable
                .Range(0, 4)
                .Select(_ =>
                    Task.Run(
                        () =>
                        {
                            for (int index = 0; index < 2_500; index++)
                                accumulator.Record(
                                    Answer() with
                                    {
                                        AnswerSource = DnsAnswerSourceEnum.Blocked,
                                    },
                                    QueryLogPrivacyLevelEnum.Full
                                );
                        },
                        CancellationToken.None
                    )
                )
        );
        long count = 0;
        do
        {
            DnsStatisticsBatch batch = await accumulator.DrainAsync();
            long total = batch
                .Metrics.SingleOrDefault(row => row is { Name: "queries.total", BucketSeconds: 60 })
                .Value;
            long blocked = batch
                .Metrics.SingleOrDefault(row =>
                    row is { Name: "queries.blocked", BucketSeconds: 60 }
                )
                .Value;
            Assert.Equal(total, blocked);
            count += total;
            await Task.Yield();
        } while (!producer.IsCompleted);

        await producer;
        DnsStatisticsBatch final = await accumulator.DrainAsync();
        count += final
            .Metrics.SingleOrDefault(row => row is { Name: "queries.total", BucketSeconds: 60 })
            .Value;
        Assert.Equal(10_000, count);
    }

    private static long Counter(DnsStatisticsBatch batch, string name, int bucketSeconds) =>
        Assert
            .Single(batch.Metrics, row => row.Name == name && row.BucketSeconds == bucketSeconds)
            .Value;

    private static long Top(DnsStatisticsBatch batch, DnsQueryTopKindEnum kind, string key) =>
        Assert.Single(batch.TopItems, row => row.Kind == kind && row.Key == key).Count;

    private static DnsQueryAnsweredEvent Answer() =>
        new(
            Hour.AddSeconds(5),
            DnsTransportProtocolEnum.Udp,
            IPAddress.Parse("::ffff:192.0.2.10"),
            "example.test",
            DnsResourceRecordTypeEnum.A,
            DnsResponseCodeEnum.NoError,
            1
        );

    /// <summary>
    ///     Supplies the subscriber's query-log privacy setting without a web host.
    /// </summary>
    private sealed class PrivacyOptions(QueryLogPrivacyLevelEnum level)
        : IOptionsMonitor<QueryLoggingOptions>
    {
        /// <inheritdoc />
        public QueryLoggingOptions CurrentValue { get; } = new() { PrivacyLevel = level };

        /// <inheritdoc />
        public QueryLoggingOptions Get(string name) => CurrentValue;

        /// <inheritdoc />
        public IDisposable OnChange(Action<QueryLoggingOptions, string> listener) => null;
    }
}
