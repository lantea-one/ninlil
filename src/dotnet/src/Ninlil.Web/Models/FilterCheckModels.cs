using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.Filtering;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     Selects a domain and the list scope for <c>POST /api/filter-check</c>.
///     The caller can inspect a client's policy without sending a DNS request.
/// </summary>
/// <param name="Domain">A DNS name of at most 253 characters.</param>
/// <param name="ClientAddress">An optional source address for network assignments, client identity and schedules.</param>
/// <param name="ClientId">The optional DoH, DoT or DoQ ClientID used for group assignments.</param>
/// <param name="AllLists">Use every enabled domain list regardless of assignment.</param>
public sealed record FilterCheckRequest(
    string Domain,
    string ClientAddress = null,
    string ClientId = null,
    bool AllLists = false
);

/// <summary>
///     Explains domain policy for the selected lists, including matches cancelled by
///     an exception in their own list. A schedule denial takes priority over list actions.
/// </summary>
/// <param name="Verdict">Blocked or Allowed for the selected scope.</param>
/// <param name="FilteringEnabled">Whether list filtering is active. Inactive filters still report matches.</param>
/// <param name="Matches">The ordinary rule matched in each list and whether an exception cancelled it.</param>
/// <param name="ScheduleBlock">The pause or schedule blocking the supplied address, if any.</param>
public sealed record FilterCheckResult(
    string Verdict,
    bool FilteringEnabled,
    IReadOnlyList<DnsDomainListMatch> Matches,
    DnsClientScheduleMatchKindEnum? ScheduleBlock
);
