using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Hygiene;

/// <summary>
///     Answers local names before global forwarding or iteration. Both resolvers check recursion
///     access first. Authoritative zones and conditional forwarders make their own decisions.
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
