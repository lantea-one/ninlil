// Define our namespace.
namespace Ninlil.Dns.Server.Nftables;

/// <summary>
///     Binds the node-local DNS to nftables mappings at startup. Only the Linux host
///     registers the subscriber and its writer, and only with explicit opt-in.
/// </summary>
public sealed class NftablesOptions
{
    /// <summary>The configuration section used by the host.</summary>
    public const string SectionName = "DnsServer:Nftables";

    /// <summary>Whether to add resolved addresses to existing nftables sets.</summary>
    public bool Enable { get; set; }

    /// <summary>Maps exact DNS names to one or both address families.</summary>
    public NftablesRule[] Rules { get; set; } = [];
}

/// <summary>
///     A single exact name and its destination sets in one nftables table. Omit
///     a set to ignore its address family. Multiple rules can share a domain.
/// </summary>
public sealed class NftablesRule
{
    /// <summary>The queried DNS name, with or without a final root dot.</summary>
    public string Domain { get; set; }

    /// <summary>Table family, one of inet, ip, or ip6.</summary>
    public string Family { get; set; } = "inet";

    /// <summary>The existing table containing the sets.</summary>
    public string Table { get; set; }

    /// <summary>The set of type ipv4_addr for A answers.</summary>
    public string IPv4Set { get; set; }

    /// <summary>The set of type ipv6_addr for AAAA answers.</summary>
    public string IPv6Set { get; set; }
}
