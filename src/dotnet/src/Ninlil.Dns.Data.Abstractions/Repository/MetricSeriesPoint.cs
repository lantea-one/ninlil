// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>Reports one bucket in a chart series.</summary>
/// <param name="Name">The series name.</param>
/// <param name="TimestampUtc">The UTC bucket start.</param>
/// <param name="Value">The value aggregated across the requested nodes.</param>
public sealed record MetricSeriesPoint(string Name, DateTimeOffset TimestampUtc, double Value);
