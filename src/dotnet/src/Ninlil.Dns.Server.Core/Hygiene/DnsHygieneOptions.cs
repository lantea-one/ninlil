// Define our namespace.
namespace Ninlil.Dns.Server.Core.Hygiene;

/// <summary>Controls local name resolution and private addresses in upstream answers.</summary>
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

    /// <summary>Remove private addresses from upstream answers. Off by default for split DNS deployments.</summary>
    public bool RebindProtection { get; set; }

    /// <summary>Query names and their descendants allowed to resolve to private addresses.</summary>
    public List<string> RebindProtectionExemptDomains { get; set; } = [];
}
