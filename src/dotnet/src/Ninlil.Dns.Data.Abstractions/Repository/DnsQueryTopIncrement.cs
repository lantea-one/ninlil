using Ninlil.Dns.Data.Abstractions.Enum;

// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>Adds to the query count for one key, node and hour.</summary>
/// <param name="NodeId">The writing node.</param>
/// <param name="BucketStartUtc">The UTC hour start.</param>
/// <param name="Kind">The kind of key being counted.</param>
/// <param name="Key">The domain or client key.</param>
/// <param name="Count">The amount to add.</param>
public sealed record DnsQueryTopIncrement(
    Guid NodeId,
    DateTimeOffset BucketStartUtc,
    DnsQueryTopKindEnum Kind,
    string Key,
    long Count
);
