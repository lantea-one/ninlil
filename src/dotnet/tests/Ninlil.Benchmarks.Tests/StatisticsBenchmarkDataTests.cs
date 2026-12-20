using Ninlil.Benchmarks.Seeding;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Enum;

// Define our namespace.
namespace Ninlil.Benchmarks.Tests;

/// <summary>Checks the two-node seed and compares the two sources of the same daily top list.</summary>
public sealed class StatisticsBenchmarkDataTests
{
    /// <summary>The comparison counts come from precisely the 24 hours used by the raw query.</summary>
    [Fact]
    public void GenerateTopItems_ForComparisonDay_MatchesTheQueryLog()
    {
        DateTimeOffset end = new(2026, 3, 4, 11, 0, 0, TimeSpan.Zero);
        DateTimeOffset anchor = end.AddMinutes(37);
        BenchmarkDataSetShape shape = BenchmarkDataSet.ShapeFor(BenchmarkScaleEnum.Small);
        DnsQueryTopItemEntity[] rows = StatisticsBenchmarkData
            .GenerateTopItems(shape, anchor, end, BenchmarkScaleEnum.Small)
            .ToArray();
        Assert.Equal(90 * 24, rows.Select(row => row.BucketStartUtc).Distinct().Count());
        Assert.All(
            rows.GroupBy(row => row.BucketStartUtc),
            group => Assert.Equal(100, group.Count())
        );
        Assert.Equal(2, rows.Select(row => row.NodeId).Distinct().Count());

        var expected = BenchmarkDataSet
            .GenerateQueryLog(shape, new(BenchmarkDataSet.RandomSeed), anchor)
            .Where(row => row.OccurredAtUtc >= end.AddDays(-1) && row.OccurredAtUtc < end)
            .GroupBy(row => row.QueriedName)
            .Select(group => (Key: group.Key, Count: group.LongCount()))
            .OrderBy(item => item.Key, StringComparer.Ordinal)
            .ToArray();
        var actual = rows.Where(row =>
                row.Kind == DnsQueryTopKindEnum.Domain && row.BucketStartUtc >= end.AddDays(-1)
            )
            .GroupBy(row => row.Key)
            .Select(group => (Key: group.Key, Count: group.Sum(row => row.Count)))
            .OrderBy(item => item.Key, StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }
}
