using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Resolution;

/// <summary>
///     Tracks which resolver or pipeline check supplied one query's final response.
///     Only the winning lookup writes the outcome. Background refreshes and internal
///     lookups must not change what the pipeline publishes for the client.
/// </summary>
public sealed class DnsQueryOutcome
{
    /// <summary>The source of the answer, including protocol responses produced by the server.</summary>
    public DnsAnswerSourceEnum AnswerSource { get; private set; } = DnsAnswerSourceEnum.Server;

    /// <summary>The selected forwarder's name or the fixed label for iterative recursion.</summary>
    public string Upstream { get; private set; }

    /// <summary>Policy applied to the selected upstream answer, even when some records remain.</summary>
    public DnsBlockKindEnum? BlockKind { get; internal set; }

    /// <summary>Records the selected source, clearing any upstream replaced by a local answer.</summary>
    public void SetSource(DnsAnswerSourceEnum source, string upstream = null)
    {
        AnswerSource = source;
        Upstream = upstream;
        BlockKind = null;
    }
}
