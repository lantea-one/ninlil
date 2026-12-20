using Ninlil.Dns.Data.Abstractions.Enum;

// Define our namespace.
namespace Ninlil.Dns.Server.Statistics;

/// <summary>
///     Defines the reserved top-item key the storage reader and console can recognize as overflow.
/// </summary>
public static class StatisticsDimensions
{
    /// <summary>
    ///     Identifies counts whose keys cannot be admitted to a top-item bucket. Actual DNS names
    ///     end in a dot, and this is outside IP address syntax.
    /// </summary>
    public const string TopOverflowKey = ":other:";
}

/// <summary>
///     Holds a detached batch of rollups ready for the periodic writer.
/// </summary>
internal sealed record DnsStatisticsBatch(
    IReadOnlyList<StatisticsCounter> Metrics,
    IReadOnlyList<StatisticsTopCount> TopItems,
    long DiscardedHours
);

/// <summary>
///     Carries one increment for a named minute or hour counter.
/// </summary>
internal readonly record struct StatisticsCounter(
    DateTimeOffset BucketUtc,
    int BucketSeconds,
    string Name,
    long Value
);

/// <summary>
///     Carries one increment for a top-item key in an hourly bucket.
/// </summary>
internal readonly record struct StatisticsTopCount(
    DateTimeOffset BucketUtc,
    DnsQueryTopKindEnum Kind,
    string Key,
    long Count
);
