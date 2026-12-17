using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.ClientSchedule;

/// <summary>
///     Carries the result of <see cref="IDnsClientScheduleEngine.EvaluateAsync" /> and identifies
///     which pause or schedule blocks the query. The
///     <see cref="Pipeline.DnsQueryProcessingPipeline" /> uses the configured denial response.
/// </summary>
public sealed class DnsClientScheduleDecision
{
    /// <summary>
    ///     This property indicates whether the client is blocked by a pause or an active schedule.
    /// </summary>
    public bool IsBlocked { get; }

    /// <summary>
    ///     This property contains a short reason for the decision, for logs only; the client never
    ///     sees it.
    /// </summary>
    public string Reason { get; }

    /// <summary>
    ///     The matching check, or <see langword="null" /> when there is no match detail.
    /// </summary>
    public DnsClientScheduleMatchKindEnum? Kind { get; }

    /// <summary>
    ///     The client ID when the matching pause or schedule is assigned directly to the client.
    /// </summary>
    public Guid? ClientId { get; }

    /// <summary>
    ///     The group ID when the matching pause or schedule is assigned to the client's group.
    /// </summary>
    public Guid? ClientGroupId { get; }

    private DnsClientScheduleDecision(
        bool isBlocked,
        string reason,
        DnsClientScheduleMatchKindEnum? kind = null,
        Guid? clientId = null,
        Guid? clientGroupId = null
    )
    {
        IsBlocked = isBlocked;
        Reason = reason;
        Kind = kind;
        ClientId = clientId;
        ClientGroupId = clientGroupId;
    }

    /// <summary>
    ///     This property contains the shared result for "not blocked".
    /// </summary>
    public static DnsClientScheduleDecision Allowed { get; } = new(false, null);

    /// <summary>
    ///     Creates a blocked decision with a reason only.
    /// </summary>
    /// <param name="reason">A short reason, such as which pause or schedule matched.</param>
    public static DnsClientScheduleDecision Blocked(string reason) => new(true, reason);

    /// <summary>
    ///     Creates a blocked decision that identifies the matching check and its assignment.
    /// </summary>
    /// <param name="kind">The kind of pause or schedule that matched.</param>
    /// <param name="reason">The reason to record in the log.</param>
    /// <param name="clientId">The client ID for a direct assignment.</param>
    /// <param name="clientGroupId">The group ID for an assignment to the client's group.</param>
    public static DnsClientScheduleDecision Blocked(
        DnsClientScheduleMatchKindEnum kind,
        string reason,
        Guid? clientId = null,
        Guid? clientGroupId = null
    ) => new(true, reason, kind, clientId, clientGroupId);
}
