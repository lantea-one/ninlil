using Ninlil.Dns.Data.Abstractions.Enum;

// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Entity;

/// <summary>Holds the hourly count for a DNS top-list key on one node.</summary>
public sealed class DnsQueryTopItemEntity : EntityBase
{
    /// <summary>The node that collected the queries.</summary>
    public Guid NodeId { get; set; }

    /// <summary>The start of the hour in UTC.</summary>
    public DateTimeOffset BucketStartUtc { get; set; }

    /// <summary>Identifies the top list the key belongs to.</summary>
    public DnsQueryTopKindEnum Kind { get; set; }

    /// <summary>The domain or client key.</summary>
    public string Key { get; set; }

    /// <summary>The number of queries counted for this key, node and hour.</summary>
    public long Count { get; set; }
}
