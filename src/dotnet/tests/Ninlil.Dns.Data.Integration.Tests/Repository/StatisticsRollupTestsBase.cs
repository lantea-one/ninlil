using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>Exercises time-series and hourly top-item rollups through the configured repositories.</summary>
public abstract class StatisticsRollupTestsBase(EngineFixtureBase fixture) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid NodeA = Guid.NewGuid();
    private static readonly Guid NodeB = Guid.NewGuid();
    private EngineDatabase database;

    /// <inheritdoc />
    public async Task InitializeAsync() => database = await fixture.CreateDatabaseAsync();

    /// <inheritdoc />
    public Task DisposeAsync() => database.DisposeAsync().AsTask();

    /// <summary>Counters combine over time and by node while retaining distinct chart buckets.</summary>
    [Fact]
    public async Task Add_OverlappingNodeCounters_SumsCountersAndListsBothNodes()
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IMetricRepository metrics = scope.ServiceProvider.GetRequiredService<IMetricRepository>();
        await metrics.AddAsync([
            new(NodeA, "dns", "queries.total", 60, Start, 5),
            new(NodeB, "dns", "queries.total", 60, Start, 3),
            new(NodeA, "dns", "queries.total", 3600, Start, 17),
            new(NodeA, "dns", "queries.total", 60, Start.AddMinutes(1), 100),
            new(NodeA, "dns", "Queries.other", 60, Start, 99),
        ]);
        DateTimeOffset end = Start.AddMinutes(1);
        Assert.Equal(
            5,
            Assert
                .Single(
                    await metrics.ListSeriesAsync(
                        "dns",
                        "queries.",
                        60,
                        Start,
                        end,
                        NodeA,
                        MetricAggregateEnum.Sum
                    )
                )
                .Value
        );
        Assert.Equal(
            8,
            Assert
                .Single(
                    await metrics.ListSeriesAsync(
                        "dns",
                        "queries.",
                        60,
                        Start,
                        end,
                        null,
                        MetricAggregateEnum.Sum
                    )
                )
                .Value
        );
        Assert.Equal(
            8,
            Assert
                .Single(await metrics.SumByNameAsync("dns", "queries.", 60, Start, end, null))
                .Value
        );
        Assert.Equal(
            17,
            Assert
                .Single(await metrics.SumByNameAsync("dns", "queries.", 3600, Start, end, null))
                .Value
        );
        Assert.Equal(
            new[] { NodeA, NodeB }.Order(),
            (await metrics.ListNodeIdsAsync(Start, end)).Order()
        );
    }

    /// <summary>A later gauge replaces its value and combined reads avoid counting shared leases twice.</summary>
    [Fact]
    public async Task Set_GaugesForTwoNodes_KeepsNewestValueAndUsesMaximum()
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IMetricRepository metrics = scope.ServiceProvider.GetRequiredService<IMetricRepository>();
        await metrics.SetAsync([new(NodeA, "dhcp-v4", "leases.active", 3600, Start, 3)]);
        await metrics.SetAsync([
            new(NodeA, "dhcp-v4", "leases.active", 3600, Start, 4),
            new(NodeB, "dhcp-v4", "leases.active", 3600, Start, 4),
        ]);
        Assert.Equal(
            4,
            Assert
                .Single(
                    await metrics.ListSeriesAsync(
                        "dhcp-v4",
                        null,
                        3600,
                        Start,
                        Start.AddHours(1),
                        NodeA,
                        MetricAggregateEnum.Max
                    )
                )
                .Value
        );
        Assert.Equal(
            4,
            Assert
                .Single(
                    await metrics.ListSeriesAsync(
                        "dhcp-v4",
                        null,
                        3600,
                        Start,
                        Start.AddHours(1),
                        null,
                        MetricAggregateEnum.Max
                    )
                )
                .Value
        );
    }

    /// <summary>Independent writers can increment a new bucket without dropping either count.</summary>
    [Fact]
    public async Task Add_ConcurrentWriters_KeepBothDeltas()
    {
        await using AsyncServiceScope first = database.Services.CreateAsyncScope();
        await using AsyncServiceScope second = database.Services.CreateAsyncScope();
        IMetricRepository a = first.ServiceProvider.GetRequiredService<IMetricRepository>();
        IMetricRepository b = second.ServiceProvider.GetRequiredService<IMetricRepository>();
        MetricIncrement delta = new(NodeA, "dns", "queries.total", 60, Start, 5);

        await Task.WhenAll(
            Task.Run(() => a.AddAsync([delta])),
            Task.Run(() => b.AddAsync([delta]))
        );

        Assert.Equal(
            10,
            Assert
                .Single(await a.SumByNameAsync("dns", null, 60, Start, Start.AddMinutes(1), null))
                .Value
        );
    }

    /// <summary>Two hours of the same key combine before the top list is limited.</summary>
    [Fact]
    public async Task Top_MatchesAcrossHoursAndNodes_AggregatesBeforeLimiting()
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IDnsQueryTopItemRepository top =
            scope.ServiceProvider.GetService<IDnsQueryTopItemRepository>();
        Assert.NotNull(top);
        await top.AddAsync([
            new(NodeA, Start, DnsQueryTopKindEnum.Domain, "example.com", 3),
            new(NodeA, Start.AddHours(1), DnsQueryTopKindEnum.Domain, "example.com", 4),
            new(NodeA, Start, DnsQueryTopKindEnum.Domain, "other.example", 6),
            new(NodeB, Start, DnsQueryTopKindEnum.Domain, "example.com", 10),
            new(NodeA, Start, DnsQueryTopKindEnum.BlockedDomain, "example.com", 100),
        ]);

        DnsQueryTopItem node = Assert.Single(
            await top.TopAsync(DnsQueryTopKindEnum.Domain, Start, Start.AddHours(2), 1, NodeA)
        );
        Assert.Equal(new DnsQueryTopItem("example.com", 7), node);
        Assert.Equal(
            new DnsQueryTopItem("example.com", 17),
            Assert.Single(
                await top.TopAsync(DnsQueryTopKindEnum.Domain, Start, Start.AddHours(2), 1, null)
            )
        );
    }

    /// <summary>Retention removes only the selected width and keeps buckets at the cutoff.</summary>
    [Fact]
    public async Task Delete_BucketStartsBeforeCutoff_RemovesOnlySelectedWidth()
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IMetricRepository metrics = scope.ServiceProvider.GetRequiredService<IMetricRepository>();
        IDnsQueryTopItemRepository top =
            scope.ServiceProvider.GetService<IDnsQueryTopItemRepository>();
        await metrics.AddAsync([
            new(NodeA, "dns", "queries.total", 60, Start, 1),
            new(NodeB, "dns", "queries.total", 60, Start, 2),
            new(NodeA, "dns", "queries.total", 60, Start.AddMinutes(1), 3),
            new(NodeA, "dns", "queries.total", 3600, Start, 4),
        ]);
        Assert.Equal(2, await metrics.DeleteOlderThanAsync(60, Start.AddMinutes(1)));
        Assert.Equal(
            3,
            Assert
                .Single(
                    await metrics.SumByNameAsync("dns", null, 60, Start, Start.AddHours(2), null)
                )
                .Value
        );
        Assert.Equal(
            4,
            Assert
                .Single(
                    await metrics.SumByNameAsync("dns", null, 3600, Start, Start.AddHours(2), null)
                )
                .Value
        );
        Assert.NotNull(top);
        await top.AddAsync([
            new(NodeA, Start, DnsQueryTopKindEnum.Domain, "example.com", 1),
            new(NodeB, Start.AddHours(1), DnsQueryTopKindEnum.Domain, "example.com", 2),
        ]);
        Assert.Equal(1, await top.DeleteOlderThanAsync(Start.AddHours(1)));
        Assert.Equal(
            2,
            Assert
                .Single(
                    await top.TopAsync(
                        DnsQueryTopKindEnum.Domain,
                        Start,
                        Start.AddHours(2),
                        1,
                        null
                    )
                )
                .Count
        );
    }
}
