using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Cluster.Options;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Statistics;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Uses the shared web host and SQLite store to check statistics registration and persistence.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class StatisticsRegistrationTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>
    ///     Verifies statistics counters identify the same node as the cluster configuration.
    /// </summary>
    [Fact]
    public void StatisticsNodeIdentity_WhenHostStarts_MatchesClusterNodeId()
    {
        Guid expected = factory
            .Services.GetRequiredService<IOptions<ClusterOptions>>()
            .Value.NodeId;
        Assert.NotEqual(Guid.Empty, expected);
        IStatisticsNodeIdentity identity = factory.Services.GetService<IStatisticsNodeIdentity>();
        Assert.NotNull(identity);
        Assert.Equal(expected, identity.NodeId);
    }

    /// <summary>
    ///     Sends blocked-answer events through the registered subscriber and checks the flushed
    ///     counters and domain series.
    /// </summary>
    [Fact]
    public async Task Flush_WhenLocalSubscriberSeesBlockedAnswers_StoresNodeCountersAndTopDomain()
    {
        IServiceProvider services = factory.Services;
        StatisticsWriter writer = services.GetService<StatisticsWriter>();
        Assert.NotNull(writer);
        Guid nodeId = services.GetRequiredService<IStatisticsNodeIdentity>().NodeId;
        DateTimeOffset utc = DateTimeOffset.UtcNow;
        DateTimeOffset minute = new(
            utc.UtcTicks - utc.UtcTicks % TimeSpan.TicksPerMinute,
            TimeSpan.Zero
        );
        DateTimeOffset hour = new(
            utc.UtcTicks - utc.UtcTicks % TimeSpan.TicksPerHour,
            TimeSpan.Zero
        );
        string domain = $"stats-{Guid.NewGuid():N}.example.test.";
        DnsQueryAnsweredEvent answer = new(
            utc,
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            domain,
            DnsResourceRecordTypeEnum.A,
            DnsResponseCodeEnum.NoError,
            0,
            AnswerSource: DnsAnswerSourceEnum.Blocked,
            ElapsedMicroseconds: 2
        );

        await using AsyncServiceScope scope = services.CreateAsyncScope();
        IDnsServerEventSubscriber<DnsQueryAnsweredEvent> subscriber = Assert.Single(
            scope.ServiceProvider.GetServices<IDnsServerEventSubscriber<DnsQueryAnsweredEvent>>(),
            subscriber => subscriber.GetType().Assembly == typeof(StatisticsWriter).Assembly
        );
        for (int index = 0; index < 3; index++)
            await subscriber.HandleAsync(answer, CancellationToken.None);

        await writer.FlushAsync();

        IMetricRepository metrics = scope.ServiceProvider.GetRequiredService<IMetricRepository>();
        IReadOnlyList<MetricSeriesPoint> series = await metrics.ListSeriesAsync(
            "dns",
            "queries.blocked",
            60,
            minute,
            minute.AddMinutes(1),
            nodeId,
            MetricAggregateEnum.Sum
        );
        Assert.Contains(series, point => point.TimestampUtc == minute && point.Value >= 3);

        IDnsQueryTopItemRepository top =
            scope.ServiceProvider.GetRequiredService<IDnsQueryTopItemRepository>();
        IReadOnlyList<DnsQueryTopItem> blocked = await top.TopAsync(
            DnsQueryTopKindEnum.BlockedDomain,
            hour,
            hour.AddHours(1),
            10000,
            nodeId
        );
        Assert.Equal(3, Assert.Single(blocked, item => item.Key == domain).Count);
    }
}
