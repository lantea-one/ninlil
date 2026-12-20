using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     This record is the REST shape of the filtering engine settings (configuration section
///     <c>DnsServer:Filtering</c>) that <c>GET /api/filtering-settings</c> returns. Use the pause and
///     resume actions to change the deadline and PATCH for other settings. Manage lists through
///     <c>/api/filter-lists</c>.
/// </summary>
/// <param name="Enable">Whether block and allow lists are applied at all. Defaults to <see langword="false" />.</param>
/// <param name="BlockResponseMode">How a blocked query is answered. NxDomain (default) denies the name, NoData returns an empty NOERROR answer, Refused declines the query, and SinkholeAddress supplies A or AAAA data and returns NODATA for other types.</param>
/// <param name="SinkholeAddressV4">The address a blocked A query gets in sinkhole mode. Defaults to <c>0.0.0.0</c>.</param>
/// <param name="SinkholeAddressV6">The address a blocked AAAA query gets in sinkhole mode. Defaults to <c>::</c>.</param>
/// <param name="SinkholeTimeToLiveSeconds">The TTL of blocked answers in seconds, including negative answers and sinkhole addresses. Defaults to 60.</param>
/// <param name="Precedence">Which list wins when a check matches both a block list and an allow list of the same kind. Defaults to allow.</param>
/// <param name="BlockCnameCloaking">Whether an answer is also blocked when one of its CNAME targets is blocked. Defaults to <see langword="true" />.</param>
/// <param name="PausedUntilUtc">When list checks resume on this server, or null without an active pause.</param>
public record FilteringSettingsDetail(
    bool Enable,
    DnsFilterBlockResponseModeEnum BlockResponseMode,
    string SinkholeAddressV4,
    string SinkholeAddressV6,
    uint SinkholeTimeToLiveSeconds,
    DnsFilterListPrecedenceEnum Precedence,
    bool BlockCnameCloaking,
    DateTimeOffset? PausedUntilUtc = null
);

/// <summary>Requests a temporary pause of domain and response list checks on this server.</summary>
/// <param name="DurationMinutes">Whole minutes from now, from 1 through 1440.</param>
public record FilteringPauseRequest(int DurationMinutes);

/// <summary>Reports the deadline saved by a filtering pause or resume action.</summary>
/// <param name="PausedUntilUtc">The new UTC deadline, or null after resuming.</param>
public record FilteringPauseStatus(DateTimeOffset? PausedUntilUtc);
