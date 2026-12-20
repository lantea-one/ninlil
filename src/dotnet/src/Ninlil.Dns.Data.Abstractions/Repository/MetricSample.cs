// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>Sets the gauge value for one node and bucket.</summary>
/// <param name="NodeId">The node that measured the gauge.</param>
/// <param name="Category">The series group.</param>
/// <param name="Name">The series name.</param>
/// <param name="BucketSeconds">The bucket width in seconds.</param>
/// <param name="TimestampUtc">The UTC bucket start.</param>
/// <param name="Value">The replacement value.</param>
public sealed record MetricSample(
    Guid NodeId,
    string Category,
    string Name,
    int BucketSeconds,
    DateTimeOffset TimestampUtc,
    double Value
);
