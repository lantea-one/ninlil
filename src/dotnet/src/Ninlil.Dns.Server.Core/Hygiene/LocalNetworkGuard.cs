using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Hygiene;

/// <summary>
///     Answers local names before global forwarding or iteration and checks upstream answers
///     for private addresses. Local answers never enter the rebind check.
/// </summary>
/// <param name="options">Live settings for unanswered local names and empty reverse zones.</param>
/// <param name="sources">Local name providers, consulted in order of precedence.</param>
public sealed class LocalNetworkGuard(
    IOptionsMonitor<DnsHygieneOptions> options,
    IEnumerable<ILocalHostNameSource> sources
)
{
    private static readonly DnsName Mailbox = DnsName.Parse("nobody.invalid");
    private static readonly DnsHygieneOptions Defaults = new();
    private readonly ILocalHostNameSource[] orderedSources =
    [
        .. sources.OrderBy(source => source.Order),
    ];

    /// <summary>Applies the default protections when a resolver is constructed without host services.</summary>
    public static LocalNetworkGuard Default { get; } = new(null, []);

    /// <summary>
    ///     Returns a complete local answer or declines so the resolver can use its upstream.
    ///     Disabling single-label protection only changes how a miss is handled.
    /// </summary>
    public ValueTask<DnsQueryResolution> TryResolveAsync(
        DnsQueryContext context,
        CancellationToken stoppingToken = default
    )
    {
        DnsMessage request = context.Request;
        if (
            request.Opcode != DnsOpcodeEnum.Query
            || request.Questions.Count != 1
            || request.Questions[0].Class != DnsClassEnum.Internet
        )
            return ValueTask.FromResult(DnsQueryResolution.NotHandled);

        DnsQuestion question = request.Questions[0];
        DnsHygieneOptions current = options?.CurrentValue ?? Defaults;
        if (question.Name.Labels.Count == 1)
            return ResolveHostAsync(
                context,
                question,
                current.KeepSingleLabelNamesLocal,
                stoppingToken
            );

        if (
            current.AnswerPrivateReverseLocally
            && LocallyServedZoneCatalog.TryGetReverseZone(question.Name, out DnsName zone)
        )
            return ValueTask.FromResult(AnswerReverse(context, question, zone));

        return ValueTask.FromResult(DnsQueryResolution.NotHandled);
    }

    /// <summary>
    ///     Checks the source addresses before DNS64 embeds them in a network-specific prefix
    ///     where the reply check can no longer identify the original private address.
    /// </summary>
    public IReadOnlyList<DnsResourceRecord> FilterDns64Source(
        DnsName name,
        IReadOnlyList<DnsResourceRecord> records
    )
    {
        DnsHygieneOptions current = options?.CurrentValue ?? Defaults;
        if (
            !current.RebindProtection
            || !records.Any(RebindAddressRanges.IsPrivate)
            || IsExempt(name, current)
        )
            return records;

        return records.Where(record => !RebindAddressRanges.IsPrivate(record)).ToArray();
    }

    private static bool IsExempt(DnsName name, DnsHygieneOptions current)
    {
        foreach (string text in current.RebindProtectionExemptDomains ?? [])
        {
            if (!DnsName.TryParse(text, out DnsName domain) || domain.IsRoot)
                continue;
            int skip = name.Labels.Count - domain.Labels.Count;
            if (skip >= 0 && DnsNameComparer.Instance.Equals(new DnsNameSuffix(name, skip), domain))
                return true;
        }

        return false;
    }

    /// <summary>
    ///     Applies the live rebind policy after the resolver reads or stores the original
    ///     answer. Returns the same message unless a record must be removed.
    /// </summary>
    public DnsMessage FilterUpstreamAnswer(
        DnsQueryContext context,
        DnsMessage response,
        bool filteredDns64Source = false
    )
    {
        if (filteredDns64Source)
            context.Outcome.BlockKind = DnsBlockKindEnum.Rebind;

        DnsHygieneOptions current = options?.CurrentValue ?? Defaults;
        if (
            !current.RebindProtection
            || !response.Answers.Exists(RebindAddressRanges.IsPrivate)
            || IsExempt(context.Request.Questions[0].Name, current)
        )
            return response;

        // Signatures authenticate the entire RRset. A changed RRset can no longer carry
        // its signature or justify the AD bit, even when a public address remains.
        DnsMessage reply = DnsQueryProcessingPipeline.CopyForReply(response);
        reply.AuthenticData = false;
        reply.Answers.RemoveAll(record =>
            RebindAddressRanges.IsPrivate(record) || SignsChangedSet(record, response.Answers)
        );
        context.Outcome.BlockKind = DnsBlockKindEnum.Rebind;
        return reply;
    }

    private static bool SignsChangedSet(
        DnsResourceRecord signature,
        List<DnsResourceRecord> original
    )
    {
        if (signature.Type != DnsResourceRecordTypeEnum.RrSig || signature.Data.Length < 2)
            return false;

        // RFC 4034 §3.1.1 puts Type Covered in the first two octets of RRSIG RDATA.
        DnsResourceRecordTypeEnum covered = (DnsResourceRecordTypeEnum)
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(signature.Data);
        foreach (DnsResourceRecord record in original)
            if (
                record.Type == covered
                && record.Name == signature.Name
                && RebindAddressRanges.IsPrivate(record)
            )
                return true;
        return false;
    }

    private async ValueTask<DnsQueryResolution> ResolveHostAsync(
        DnsQueryContext context,
        DnsQuestion question,
        bool keepLocal,
        CancellationToken stoppingToken
    )
    {
        foreach (ILocalHostNameSource source in orderedSources)
        {
            LocalHostNameAnswer answer = await source.FindAsync(
                question.Name,
                question.Type,
                context.RemoteAddress,
                stoppingToken
            );
            if (!answer.Exists)
                continue;

            DnsMessage response = Reply(context, answer.AnswerSource);
            foreach (DnsResourceRecord record in answer.Records)
                response.Answers.Add(
                    record.Name == question.Name
                        ? record
                        : new DnsResourceRecord(
                            question.Name,
                            record.Type,
                            record.Class,
                            record.TimeToLive,
                            record.Data
                        )
                );
            return DnsQueryResolution.Handled(response);
        }

        if (!keepLocal)
            return DnsQueryResolution.NotHandled;

        // There is no local zone for a bare name. An SOA would let a negative cache hide a
        // registration made just after this query.
        DnsMessage missing = Reply(context, DnsAnswerSourceEnum.Server);
        missing.ResponseCode = DnsResponseCodeEnum.NxDomain;
        return DnsQueryResolution.Handled(missing);
    }

    private static DnsQueryResolution AnswerReverse(
        DnsQueryContext context,
        DnsQuestion question,
        DnsName zone
    )
    {
        // RFC 6303 §3 specifies an empty authoritative zone. Only its apex exists.
        const uint ttl = 10800;
        DnsMessage response = Reply(context, DnsAnswerSourceEnum.Server);
        response.IsAuthoritativeAnswer = true;
        bool apex = question.Name == zone;
        if (!apex)
            response.ResponseCode = DnsResponseCodeEnum.NxDomain;

        if (apex && question.Type is DnsResourceRecordTypeEnum.NS or DnsResourceRecordTypeEnum.Any)
            response.Answers.Add(
                new DnsResourceRecord(
                    zone,
                    DnsResourceRecordTypeEnum.NS,
                    DnsClassEnum.Internet,
                    ttl,
                    new NsRecordDataCodec().Write(new NsRecordData(zone))
                )
            );

        if (!apex || question.Type != DnsResourceRecordTypeEnum.NS)
        {
            SoaRecordData data = new(zone, Mailbox, 1, 3600, 1200, 604800, ttl);
            DnsResourceRecord soa = new(
                zone,
                DnsResourceRecordTypeEnum.Soa,
                DnsClassEnum.Internet,
                ttl,
                new SoaRecordDataCodec().Write(data)
            );
            if (
                apex
                && question.Type is DnsResourceRecordTypeEnum.Soa or DnsResourceRecordTypeEnum.Any
            )
                response.Answers.Add(soa);
            else
                response.AuthorityRecords.Add(soa);
        }
        return DnsQueryResolution.Handled(response);
    }

    private static DnsMessage Reply(DnsQueryContext context, DnsAnswerSourceEnum source)
    {
        context.Outcome.SetSource(source);
        DnsMessage request = context.Request;
        return new DnsMessage
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            RecursionDesired = request.RecursionDesired,
            RecursionAvailable = true,
            CheckingDisabled = request.CheckingDisabled,
            Questions = [.. request.Questions],
            Edns = request.Edns is null
                ? null
                : new DnsEdnsOptions(
                    0,
                    DnsQueryDispatcher.DefaultUdpPayloadSizeOctets,
                    request.Edns.DnssecOk,
                    []
                ),
        };
    }
}
