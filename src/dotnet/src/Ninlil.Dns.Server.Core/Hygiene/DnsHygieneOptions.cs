// Define our namespace.
namespace Ninlil.Dns.Server.Core.Hygiene;

/// <summary>Controls which local names the global forwarder and recursive resolver keep off upstreams.</summary>
public sealed class DnsHygieneOptions
{
    /// <summary>Configuration section bound by the DNS server core.</summary>
    public const string SectionName = "DnsServer:Hygiene";

    /// <summary>Serve empty reverse zones for locally scoped addresses (RFC 6303 §3).</summary>
    public bool AnswerPrivateReverseLocally { get; set; } = true;

    /// <summary>Return a name error when no local source recognizes a single-label name.</summary>
    public bool KeepSingleLabelNamesLocal { get; set; } = true;

    /// <summary>Hosted domain to search for single-label names. An empty value disables this source.</summary>
    public string LocalDomain { get; set; } = string.Empty;
}
