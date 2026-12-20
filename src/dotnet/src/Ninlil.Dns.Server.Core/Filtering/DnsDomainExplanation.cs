using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Filtering;

/// <summary>
///     Describes how matching domain lists combine under the configured precedence.
///     The filter check uses this result to explain a verdict to an operator.
/// </summary>
/// <param name="IsBlocked">Whether domain filtering denies the name.</param>
/// <param name="FilteringEnabled">Whether filtering is active.</param>
/// <param name="Matches">Each inspected list with a matching ordinary rule, including cancelled matches.</param>
public sealed record DnsDomainExplanation(
    bool IsBlocked,
    bool FilteringEnabled,
    IReadOnlyList<DnsDomainListMatch> Matches
);

/// <summary>A matching rule from one domain list and its effect on the verdict.</summary>
/// <param name="ListId">The list's identifier.</param>
/// <param name="ListName">The list's display name.</param>
/// <param name="Action">The list's allow or block action.</param>
/// <param name="Rule">The first ordinary rule that matches the domain in this list.</param>
/// <param name="CancelledByException">Whether a matching exception in the same list cancels the rule.</param>
public sealed record DnsDomainListMatch(
    Guid ListId,
    string ListName,
    DnsFilterListActionEnum Action,
    string Rule,
    bool CancelledByException
);
