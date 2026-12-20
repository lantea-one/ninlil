// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Enum;

/// <summary>Selects the DNS question or client keys counted in an hourly rollup.</summary>
public enum DnsQueryTopKindEnum
{
    /// <summary>Counts all queried domains.</summary>
    Domain,

    /// <summary>Counts domains blocked by policy.</summary>
    BlockedDomain,

    /// <summary>Counts queries per client or anonymized subnet.</summary>
    Client,
}
