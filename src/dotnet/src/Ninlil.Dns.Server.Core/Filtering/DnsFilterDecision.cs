using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Filtering;

/// <summary>
///     Carries a denial reason and optional match details from an <see cref="IDnsFilterEngine" />
///     check. When no block wins, the engine returns the shared <see cref="Allowed" /> result.
/// </summary>
public sealed class DnsFilterDecision
{
    /// <summary>
    ///     This property indicates whether the client, query or response is denied.
    /// </summary>
    public bool IsDenied { get; }

    /// <summary>
    ///     This property contains a short reason for the decision (such as the matching list's
    ///     name), for logs only; the client never sees it.
    /// </summary>
    public string Reason { get; }

    /// <summary>
    ///     The filter check that denied the query, if the caller has match details.
    /// </summary>
    public DnsFilterMatchKindEnum? Kind { get; }

    /// <summary>
    ///     The identifier of the matching block list, if known.
    /// </summary>
    public Guid? ListId { get; }

    /// <summary>
    ///     The name of the matching block list, if known.
    /// </summary>
    public string ListName { get; }

    /// <summary>
    ///     The matching domain entry, CNAME target or IP address, if known.
    /// </summary>
    public string MatchedRule { get; }

    private DnsFilterDecision(
        bool isDenied,
        string reason,
        DnsFilterMatchKindEnum? kind = null,
        Guid? listId = null,
        string listName = null,
        string matchedRule = null
    )
    {
        IsDenied = isDenied;
        Reason = reason;
        Kind = kind;
        ListId = listId;
        ListName = listName;
        MatchedRule = matchedRule;
    }

    /// <summary>
    ///     This property contains the shared result for "nothing denied this."
    /// </summary>
    public static DnsFilterDecision Allowed { get; } = new(false, null);

    /// <summary>
    ///     This method builds the result for "a block list matched, and no allow list overrode
    ///     it."
    /// </summary>
    /// <param name="reason">A short reason, such as the matching list's name.</param>
    public static DnsFilterDecision Denied(string reason) => new(true, reason);

    /// <summary>
    ///     This method builds a denied decision with details of the winning block list.
    /// </summary>
    /// <param name="kind">The check that found the match.</param>
    /// <param name="listId">The matching block list's identifier.</param>
    /// <param name="listName">The matching block list's name.</param>
    /// <param name="matchedRule">The matching domain entry, CNAME target or IP address.</param>
    /// <param name="reason">A short reason for diagnostic logs.</param>
    public static DnsFilterDecision Denied(
        DnsFilterMatchKindEnum kind,
        Guid? listId,
        string listName,
        string matchedRule,
        string reason
    ) => new(true, reason, kind, listId, listName, matchedRule);
}
