// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>Reports the aggregate count for one domain or client key.</summary>
/// <param name="Key">The domain or client key.</param>
/// <param name="Count">The count across the selected nodes and hours.</param>
public sealed record DnsQueryTopItem(string Key, long Count);
