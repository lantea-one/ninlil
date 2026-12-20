// Define our namespace.
namespace Ninlil.Dns.Server.Statistics;

/// <summary>
///     Controls collection, persistence and retention for periodic DNS and DHCP statistics.
/// </summary>
public sealed class StatisticsOptions
{
    /// <summary>
    ///     Names the configuration section bound by the statistics registration.
    /// </summary>
    public const string SectionName = "Statistics";

    /// <summary>
    ///     Enables DNS and DHCP statistics collection and its background writer at host startup.
    /// </summary>
    public bool Enable { get; set; } = true;

    /// <summary>
    ///     Keeps minute buckets for this long.
    /// </summary>
    public TimeSpan MinuteRetention { get; set; } = TimeSpan.FromDays(2);

    /// <summary>
    ///     Keeps hourly metrics and top-item buckets for this long.
    /// </summary>
    public TimeSpan HourlyRetention { get; set; } = TimeSpan.FromDays(90);

    /// <summary>
    ///     Limits distinct top-item keys for each kind during one UTC hour.
    /// </summary>
    public int MaxKeysPerHour { get; set; } = 10_000;

    /// <summary>
    ///     Sets the time between background writes.
    /// </summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromMinutes(1);
}
