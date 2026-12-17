using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     This class carries one query log entry, as returned in the pages of
///     <c>GET /api/query-log</c> and the client activity route. Both require
///     <c>querylog:read</c>. The privacy level in force at the time of writing controls
///     which details the stored entry contains.
/// </summary>
/// <param name="Id">The entry's identifier.</param>
/// <param name="OccurredAtUtc">The UTC date and time the query was answered.</param>
/// <param name="ClientAddress">The client's source address, or <see langword="null" /> if it was not known or not kept.</param>
/// <param name="Protocol">The transport the query arrived over.</param>
/// <param name="QueriedName">The queried name in presentation form, or <see langword="null" /> if there was no question or the name was redacted.</param>
/// <param name="QueriedType">The queried record type, or <see langword="null" /> if the query had no question.</param>
/// <param name="ResponseCode">The response code the answer was sent with.</param>
/// <param name="AnswerCount">How many records the answer section held.</param>
/// <param name="ClientIdentifier">
///     The client's persistent identifier (a MAC address or DUID), resolved when the entry was
///     written, or <see langword="null" /> when it was not resolved or the privacy level hides it.
/// </param>
/// <param name="ClientProtocolVersion">
///     Which identifier space <c>clientIdentifier</c> belongs to, or
///     <see langword="null" /> when <c>clientIdentifier</c> is <see langword="null" />.
/// </param>
/// <param name="Opcode">The DNS operation name, such as <c>Query</c> or <c>Update</c>. An unassigned opcode is returned as a numeric string.</param>
/// <param name="AnswerSource">The component or policy that supplied the final reply.</param>
/// <param name="Upstream">The configured label of the upstream that supplied the reply, when available.</param>
/// <param name="ElapsedMicroseconds">The processing time in microseconds, or zero when unavailable.</param>
/// <param name="IsAuthenticData">Whether the response carried the AD (Authentic Data) bit.</param>
/// <param name="BlockKind">The policy that denied the query, if applicable.</param>
/// <param name="BlockListId">The identifier of the winning block list, if one matched.</param>
/// <param name="BlockListName">The name of the block list at the time of the reply, if one matched.</param>
/// <param name="BlockRule">The matching rule text, when available and allowed by the privacy level.</param>
/// <param name="AnswerSummary">Up to 512 characters of answer records, when available and allowed by the privacy level.</param>
public record DnsQueryLogEntryDetail(
    Guid Id,
    DateTimeOffset OccurredAtUtc,
    string ClientAddress,
    DnsTransportProtocolEnum Protocol,
    string QueriedName,
    DnsResourceRecordTypeEnum? QueriedType,
    DnsResponseCodeEnum ResponseCode,
    int AnswerCount,
    string ClientIdentifier,
    InternetProtocolVersionEnum? ClientProtocolVersion,
    string Opcode,
    DnsAnswerSourceEnum AnswerSource,
    string Upstream,
    long ElapsedMicroseconds,
    bool IsAuthenticData,
    DnsBlockKindEnum? BlockKind,
    Guid? BlockListId,
    string BlockListName,
    string BlockRule,
    string AnswerSummary
);

/// <summary>
///     This class carries the outcome of clearing the query log (<c>DELETE /api/query-log</c>).
/// </summary>
/// <param name="DeletedCount">How many entries were permanently removed.</param>
public record QueryLogClearResult(int DeletedCount);
