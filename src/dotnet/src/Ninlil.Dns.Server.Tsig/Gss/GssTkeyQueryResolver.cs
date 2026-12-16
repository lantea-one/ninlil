using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Gss;

/// <summary>
///     Accepts GSS-TSIG TKEY negotiations and authenticated key deletions before zone resolution.
///     The pipeline signs an established exchange with the exact context that accepted its last token.
/// </summary>
internal sealed class GssTkeyQueryResolver(GssContextStore contexts, TsigKeyLookupCache hmacKeys)
    : IDnsQueryResolver
{
    private static readonly DnsName Algorithm = DnsName.Parse("gss-tsig");
    private static readonly TkeyRecordDataCodec Codec = new();

    /// <inheritdoc />
    public async ValueTask<DnsQueryResolution> TryResolveAsync(
        DnsQueryContext context,
        CancellationToken stoppingToken = default
    )
    {
        DnsMessage request = context.Request;
        if (
            request.Opcode != DnsOpcodeEnum.Query
            || request.Questions.Count == 0
            || request.Questions[0].Type != DnsResourceRecordTypeEnum.TKey
        )
            return DnsQueryResolution.NotHandled;

        // RFC 2930 §§3–4 allow one TKEY in the additional section. TSIG and OPT are already
        // separated from this collection by the wire reader.
        if (
            request.IsResponse
            || request.Questions.Count != 1
            || request.Answers.Count != 0
            || request.AuthorityRecords.Count != 0
        )
            return Reply(request, DnsResponseCodeEnum.FormatError);

        DnsResourceRecord record = null;
        foreach (DnsResourceRecord additional in request.AdditionalRecords)
        {
            if (additional.Type != DnsResourceRecordTypeEnum.TKey)
                continue;
            if (record is not null)
                return Reply(request, DnsResponseCodeEnum.FormatError);
            record = additional;
        }
        DnsName key = request.Questions[0].Name;
        if (record is null || record.Name != key)
            return Reply(request, DnsResponseCodeEnum.FormatError);

        TkeyRecordData data;
        try
        {
            data = (TkeyRecordData)Codec.Read(record.Data);
        }
        catch (FormatException)
        {
            return Reply(request, DnsResponseCodeEnum.FormatError);
        }

        if (data.Error != DnsResponseCodeEnum.NoError || data.OtherData.Length != 0)
            return Reply(request, DnsResponseCodeEnum.FormatError);
        if (data.Mode is not (TkeyModeEnum.GssApiNegotiation or TkeyModeEnum.KeyDeletion))
            return Answer(request, data, DnsResponseCodeEnum.BadMode);
        if (data.Algorithm != Algorithm)
            return Answer(request, data, DnsResponseCodeEnum.BadAlgorithm);
        if (key.IsRoot)
            return Answer(request, data, DnsResponseCodeEnum.BadName);
        if (data.Mode == TkeyModeEnum.KeyDeletion)
            return Delete(context, data);

        // RFC 3645 §4.1.1 requires a fresh key name for a new association. A separate
        // established signature would also compete with the mandatory final GSS signature.
        if (request.Tsig is not null || context.TransactionSignature is not null)
            return Reply(request, DnsResponseCodeEnum.Refused);
        if (await hmacKeys.FindAsync(key.ToString(), stoppingToken) is not null)
            return Answer(request, data, DnsResponseCodeEnum.BadName);
        if (data.KeyData.Length == 0)
            return Answer(request, data, DnsResponseCodeEnum.BadKey);

        // RFC 2930 §4.3 ignores the peer's GSS-mode inception and expiry. The store enforces
        // the underlying provider lifetime required by RFC 3645 §4.2.
        GssStepResult step = contexts.Step(
            key,
            data.KeyData,
            tcpPeer: context.Protocol == DnsTransportProtocolEnum.Tcp ? context.RemoteAddress : null
        );
        if (step.Status == GssStepStatus.NameInUse)
            return Answer(request, data, DnsResponseCodeEnum.BadName);
        if (step.Status == GssStepStatus.Capacity)
            return Reply(request, DnsResponseCodeEnum.ServerFailure);
        if (step.Status == GssStepStatus.Rejected)
            return Answer(request, data, DnsResponseCodeEnum.BadKey);

        context.AbandonNegotiation = step.Abandon;
        if (context.Protocol == DnsTransportProtocolEnum.Udp)
            context.RetainNegotiationForTcp = () => step.RetainForTcp(context.RemoteAddress);
        if (step.Status == GssStepStatus.Established)
        {
            // RFC 3645 §4.1.3 signs even an unsigned query's final reply. A null request
            // MAC distinguishes it from a response to a signed message.
            context.ResponseSignature = new DnsTransactionSignature(
                key.ToString(),
                true,
                DnsResponseCodeEnum.NoError,
                new DnsTsigOptions(
                    key,
                    Algorithm,
                    0,
                    0,
                    null,
                    request.Id,
                    DnsResponseCodeEnum.NoError,
                    []
                )
            )
            {
                Principal = step.Lease.Principal,
                SigningLease = step.Lease,
            };

            if (step.Token is not { Length: > 0 })
                return Reply(request, DnsResponseCodeEnum.NoError, record);
        }

        return Answer(request, data, DnsResponseCodeEnum.NoError, step.Token);
    }

    private DnsQueryResolution Delete(DnsQueryContext context, TkeyRecordData data)
    {
        DnsMessage request = context.Request;
        // RFC 2930 §§3, 4.2 require authenticated deletion. Only the verified holder of
        // this particular GSS association may retire it, using its lease rather than a name lookup.
        if (
            request.Tsig is null
            || context.TransactionSignature is not { IsVerified: true } signature
        )
            return Reply(request, DnsResponseCodeEnum.NotAuthoritative);

        if (
            request.Tsig.KeyName != request.Questions[0].Name
            || request.Tsig.AlgorithmName != Algorithm
            || signature.SigningLease is not GssReplyLease lease
        )
            return Reply(request, DnsResponseCodeEnum.Refused);

        return Answer(
            request,
            data,
            contexts.Retire(lease) ? DnsResponseCodeEnum.NoError : DnsResponseCodeEnum.BadName
        );
    }

    private static DnsQueryResolution Answer(
        DnsMessage request,
        TkeyRecordData input,
        DnsResponseCodeEnum error,
        byte[] token = null
    )
    {
        // RFC 2930 §2.6 puts TKEY errors in the record while the message RCODE remains NOERROR.
        TkeyRecordData data = new(input.Algorithm, 0, 0, input.Mode, error, token ?? [], []);
        DnsResourceRecord answer = new(
            request.Questions[0].Name,
            DnsResourceRecordTypeEnum.TKey,
            DnsClassEnum.Any,
            0,
            Codec.Write(data)
        );
        return Reply(request, DnsResponseCodeEnum.NoError, answer);
    }

    private static DnsQueryResolution Reply(
        DnsMessage request,
        DnsResponseCodeEnum code,
        DnsResourceRecord answer = null
    )
    {
        DnsMessage response = new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            RecursionDesired = request.RecursionDesired,
            CheckingDisabled = request.CheckingDisabled,
            Questions = [.. request.Questions],
            ResponseCode = code,
        };
        if (answer is not null)
            response.Answers.Add(answer);
        return DnsQueryResolution.Handled(response);
    }
}
