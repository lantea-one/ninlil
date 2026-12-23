using System.Net;
using System.Text.Json.Serialization;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Events;

/// <summary>
///     This event is published by <see cref="Pipeline.DnsQueryProcessingPipeline" /> once per
///     answered query, just before the response is sent, whichever step produced it (a
///     resolver, the dispatcher, a cookie, schedule or filter denial, or a rewrite). A transport
///     size drop retains the answer metadata without a local address snapshot. Queries dropped
///     before an answer is built publish nothing. The query log, client presence tracking and
///     the live events hub subscribe to it.
///     <para>
///         It carries a serializable summary rather than the <see cref="Resolution.DnsQueryContext" />
///         and <see cref="Common.Wire.DnsMessage" />, so it can cross a message broker.
///     </para>
/// </summary>
/// <param name="OccurredAtUtc">The UTC date and time the query finished being processed.</param>
/// <param name="Protocol">The transport the query arrived over.</param>
/// <param name="RemoteAddress">The client's source address.</param>
/// <param name="QueriedName">The queried name in presentation form, or <see langword="null" /> if the query had no question.</param>
/// <param name="QueriedType">The queried record type, or <see langword="null" /> if the query had no question.</param>
/// <param name="ResponseCode">The response code the answer was sent with.</param>
/// <param name="AnswerCount">How many records the Answer section carried, counted before any UDP truncation.</param>
/// <param name="Opcode">The operation requested by the client, including UPDATE.</param>
/// <param name="AnswerSource">The resolver or policy that supplied the final reply.</param>
/// <param name="Upstream">The configured forwarder or conditional zone name, or <c>recursive</c> for an iterative lookup.</param>
/// <param name="ElapsedMicroseconds">Processing time in microseconds. A missing measurement is zero.</param>
/// <param name="IsAuthenticData">Whether the reply carries the AD bit.</param>
/// <param name="BlockKind">The filter, pause or schedule check that denied the query.</param>
/// <param name="BlockListId">The winning block list's identifier, if a list matched.</param>
/// <param name="BlockListName">The list name when the query was answered.</param>
/// <param name="BlockRule">The matching list entry, CNAME target or address.</param>
/// <param name="AnswerSummary">Up to 512 characters of answer records when requested by the query log.</param>
public record DnsQueryAnsweredEvent(
    DateTimeOffset OccurredAtUtc,
    DnsTransportProtocolEnum Protocol,
    IPAddress RemoteAddress,
    string QueriedName,
    DnsResourceRecordTypeEnum? QueriedType,
    DnsResponseCodeEnum ResponseCode,
    int AnswerCount,
    DnsOpcodeEnum Opcode = DnsOpcodeEnum.Query,
    DnsAnswerSourceEnum AnswerSource = DnsAnswerSourceEnum.Server,
    string Upstream = null,
    long ElapsedMicroseconds = 0,
    bool IsAuthenticData = false,
    DnsBlockKindEnum? BlockKind = null,
    Guid? BlockListId = null,
    string BlockListName = null,
    string BlockRule = null,
    string AnswerSummary = null
) : IDnsServerEvent
{
    /// <summary>
    ///     A bounded snapshot of addresses for the question name or its aliases, requested
    ///     by <see cref="IDnsAnswerAddressPolicy" /> for local subscribers only.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<IPAddress> LocalAnswerAddresses { get; init; } = [];
}
