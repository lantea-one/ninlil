using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Resolution;

public partial class AuthoritativeQueryResolver
{
    private const int MaxAliasHops = 16;

    /// <summary>
    ///     Shares a single loop guard across nested apex lookups. Each dispatch has a fresh
    ///     outcome and no client wire data or TSIG credentials. The client identity and RD
    ///     flag still govern access to forwarding and recursion.
    /// </summary>
    private sealed record AliasLookup : DnsQueryContext
    {
        /// <summary>Names visited by both ANAME and CNAME steps, starting with the original apex.</summary>
        public HashSet<DnsName> Visited { get; }

        /// <summary>Builds one internal query without announcing a second client request.</summary>
        public AliasLookup(DnsQueryContext client, DnsQuestion question, HashSet<DnsName> visited)
            : base(
                new DnsMessage
                {
                    Id = client.Request.Id,
                    RecursionDesired = client.Request.RecursionDesired,
                    Questions = [question],
                },
                client.Protocol,
                client.RemoteAddress,
                client.ReceivedAtUtc,
                ClientId: client.ClientId
            )
        {
            IsInternalLookup = true;
            Visited = visited;
        }
    }

    /// <summary>
    ///     An ANAME is zone metadata. Only the terminal address RRset is served at the
    ///     original owner. A missing target cannot make an existing apex NXDOMAIN.
    /// </summary>
    private async ValueTask<DnsQueryResolution> ResolveAnameAsync(
        DnsQueryContext context,
        CachedZone zone,
        DnsQuestion question,
        CancellationToken stoppingToken
    )
    {
        HashSet<DnsName> visited = context is AliasLookup lookup ? lookup.Visited : [question.Name];
        DnsName target = zone.ApexAlias;
        uint ttl = uint.MaxValue;
        DnsMessage reply = null;
        while (dispatcher is not null && visited.Count <= MaxAliasHops && visited.Add(target))
        {
            stoppingToken.ThrowIfCancellationRequested();
            // A reply may already contain the next CNAME link or its addresses.
            // Otherwise dispatch a fresh question for that owner only.
            if (
                reply is null
                || !reply.Answers.Any(r =>
                    r.Name == target
                    && r.Class == DnsClassEnum.Internet
                    && (r.Type == DnsResourceRecordTypeEnum.Cname || r.Type == question.Type)
                )
            )
            {
                DnsQuestion targetQuestion = new(target, question.Type, DnsClassEnum.Internet);
                reply = await dispatcher.Value.DispatchAsync(
                    new AliasLookup(context, targetQuestion, visited),
                    stoppingToken
                );
                if (
                    !reply.IsResponse
                    || reply.IsTruncated
                    || reply.Opcode != DnsOpcodeEnum.Query
                    || reply.Questions.Count != 1
                    || reply.Questions[0] != targetQuestion
                    || reply.ResponseCode
                        is not (DnsResponseCodeEnum.NoError or DnsResponseCodeEnum.NxDomain)
                )
                    return Failure();

                if (reply.ResponseCode == DnsResponseCodeEnum.NxDomain)
                    return NoData();
            }

            DnsName next = null;
            List<DnsResourceRecord> addresses = [];
            foreach (DnsResourceRecord record in reply.Answers)
            {
                if (record.Name != target || record.Class != DnsClassEnum.Internet)
                    continue;
                if (record.Type == DnsResourceRecordTypeEnum.Cname)
                {
                    if (
                        ReadCanonicalName(record.Data) is not { } alias
                        || (next is not null && next != alias)
                    )
                        return Failure();
                    next = alias;
                }
                else if (record.Type == question.Type)
                {
                    if (
                        record.Data.Length
                        != (question.Type == DnsResourceRecordTypeEnum.A ? 4 : 16)
                    )
                        return Failure();
                    addresses.Add(record);
                }
                else
                    continue;
                ttl = Math.Min(ttl, record.TimeToLive);
            }

            if (next is not null)
            {
                if (addresses.Count != 0)
                    return Failure();
                target = next;
                continue;
            }

            if (addresses.Count == 0)
            {
                // A referral is not proof of absence (RFC 2308 §2.2).
                if (
                    reply.AuthorityRecords.Any(r => r.Type == DnsResourceRecordTypeEnum.NS)
                    && !reply.AuthorityRecords.Any(r => r.Type == DnsResourceRecordTypeEnum.Soa)
                )
                    return Failure();
                return NoData();
            }

            // RFC 2181 §5.2 requires one TTL per RRset. No address may outlive
            // the shortest alias link or address that produced the set.
            DnsMessage result = CreateAnswerHeader(context.Request, isAuthoritative: true);
            // The pipeline still needs to check hidden names against the client's
            // domain lists. Only the outermost alias supplies a response to the pipeline.
            if (context is not AliasLookup)
                result.LocalAliasTargets = [.. visited.Where(n => n != question.Name)];
            result.Answers.AddRange(
                addresses
                    .Select(address => new DnsResourceRecord(
                        question.Name,
                        question.Type,
                        DnsClassEnum.Internet,
                        ttl,
                        address.Data
                    ))
                    .Distinct()
            );
            return DnsQueryResolution.Handled(result);
        }

        return Failure();

        DnsQueryResolution NoData()
        {
            DnsMessage negative = BuildNegativeResponse(
                context.Request,
                zone,
                false,
                question.Name,
                context.Request.Edns?.DnssecOk == true,
                null
            );
            // RFC 2308 §5 limits negative caching to the smaller of the SOA TTL and
            // MINIMUM. Both zones and every traversed CNAME constrain this answer.
            if (negative.AuthorityRecords.Count > 0)
            {
                DnsResourceRecord soa = negative.AuthorityRecords[0];
                uint limit = Math.Min(ttl, TargetNegativeTtl(reply));
                negative.AuthorityRecords[0] = new DnsResourceRecord(
                    soa.Name,
                    soa.Type,
                    soa.Class,
                    Math.Min(soa.TimeToLive, limit),
                    soa.Data
                );
            }
            return DnsQueryResolution.Handled(negative);
        }

        DnsQueryResolution Failure()
        {
            DnsMessage failed = CreateAnswerHeader(context.Request, isAuthoritative: false);
            failed.ResponseCode = DnsResponseCodeEnum.ServerFailure;
            return DnsQueryResolution.Handled(failed);
        }
    }

    private static uint TargetNegativeTtl(DnsMessage reply)
    {
        DnsResourceRecord soa = reply.AuthorityRecords.FirstOrDefault(r =>
            r.Type == DnsResourceRecordTypeEnum.Soa && r.Class == DnsClassEnum.Internet
        );
        if (soa is null)
            return 0;

        try
        {
            var data = (SoaRecordData)DnsRecordDataCodecRegistry.Decode(soa.Type, soa.Data);
            uint ttl = Math.Min(soa.TimeToLive, data.MinimumTtlSeconds);
            foreach (DnsResourceRecord record in reply.Answers)
                if (record.Type == DnsResourceRecordTypeEnum.Cname)
                    ttl = Math.Min(ttl, record.TimeToLive);
            return ttl;
        }
        catch (Exception e)
            when (e
                    is ArgumentException
                        or NotSupportedException
                        or IndexOutOfRangeException
                        or FormatException
            )
        {
            return 0;
        }
    }

    private static DnsName ReadCanonicalName(byte[] data)
    {
        if (data.Length is 0 or > DnsName.MaximumWireLength)
            return null;
        try
        {
            var record = (CnameRecordData)
                DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Cname, data);
            return record.Target.WireLength == data.Length ? record.Target : null;
        }
        catch (Exception e)
            when (e
                    is ArgumentException
                        or NotSupportedException
                        or IndexOutOfRangeException
                        or FormatException
            )
        {
            return null;
        }
    }
}
