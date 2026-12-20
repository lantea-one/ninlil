// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>Adds a counter delta to one node and bucket.</summary>
/// <param name="NodeId">The node that collected the count.</param>
/// <param name="Category">The series group.</param>
/// <param name="Name">The series name.</param>
/// <param name="BucketSeconds">The bucket width in seconds.</param>
/// <param name="TimestampUtc">The UTC bucket start.</param>
/// <param name="Delta">The amount to add.</param>
public sealed record MetricIncrement(
    Guid NodeId,
    string Category,
    string Name,
    int BucketSeconds,
    DateTimeOffset TimestampUtc,
    double Delta
);
