using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Events;

/// <summary>
///     Builds a local subscriber's address snapshot from the final Answer section. Only the
///     queried owner and its CNAME chain can supply addresses, regardless of record order.
/// </summary>
internal static class DnsAnswerAddresses
{
    private const int MaxAddresses = 64;
    private const int MaxAliases = 16;

    /// <summary>Checks the query and outcome before asking for an opt-in address snapshot.</summary>
    public static bool Requested(
        IDnsAnswerAddressPolicy policy,
        DnsMessage request,
        DnsQueryAnsweredEvent answered
    ) =>
        policy is not null
        && answered.AnswerCount > 0
        && answered.ResponseCode == DnsResponseCodeEnum.NoError
        && answered.BlockKind is null
        && answered.AnswerSource
            is not (DnsAnswerSourceEnum.Blocked or DnsAnswerSourceEnum.ZoneTransfer)
        && !request.IsResponse
        && !request.IsTruncated
        && request.Opcode == DnsOpcodeEnum.Query
        && request.ResponseCode == DnsResponseCodeEnum.NoError
        && request.Edns is not { Version: > 0 }
        && request.Questions.Count == 1
        && request.Questions[0].Class == DnsClassEnum.Internet
        && request.Questions[0].Type
            is DnsResourceRecordTypeEnum.A
                or DnsResourceRecordTypeEnum.Aaaa
                or DnsResourceRecordTypeEnum.Any
        && policy.ShouldCapture(request.Questions[0].Name);

    /// <summary>Captures up to 64 distinct addresses, following at most 16 alias links.</summary>
    public static IReadOnlyList<IPAddress> Capture(DnsMessage request, DnsMessage response)
    {
        DnsQuestion question = request.Questions[0];
        if (
            !response.IsResponse
            || response.IsTruncated
            || response.Id != request.Id
            || response.Opcode != DnsOpcodeEnum.Query
            || response.ResponseCode != DnsResponseCodeEnum.NoError
            || response.Questions.Count != 1
            || response.Questions[0] != question
        )
            return [];

        // RFC 1034 §3.6.2 gives a CNAME owner one canonical target and no address data.
        // Scanning only reachable owners bounds work on cycles without indexing every name.
        DnsName owner = question.Name;
        for (int hop = 0; hop <= MaxAliases; hop++)
        {
            DnsResourceRecord alias = null;
            bool hasAddress = false;
            foreach (DnsResourceRecord record in response.Answers)
            {
                if (record.Class != DnsClassEnum.Internet || record.Name != owner)
                    continue;

                if (record.Type == DnsResourceRecordTypeEnum.Cname)
                {
                    if (alias is not null && !alias.Data.AsSpan().SequenceEqual(record.Data))
                        return [];
                    alias = record;
                }
                else if (
                    record.Type is DnsResourceRecordTypeEnum.A or DnsResourceRecordTypeEnum.Aaaa
                )
                    hasAddress = true;
            }

            if (alias is null)
                return hasAddress ? Addresses(response.Answers, owner, question.Type) : [];

            if (hasAddress || hop == MaxAliases || TargetOf(alias.Data) is not { } target)
                return [];
            owner = target;
        }
        return [];
    }

    private static DnsName TargetOf(byte[] data)
    {
        // DnsMessageReader expands compression pointers inside CNAME RDATA. A valid
        // uncompressed record contains exactly one name, with no trailing bytes.
        if (data.Length is 0 or > DnsName.MaximumWireLength)
            return null;

        try
        {
            CnameRecordData alias = (CnameRecordData)
                DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Cname, data);
            return alias.Target.WireLength == data.Length ? alias.Target : null;
        }
        catch (Exception error)
            when (error
                    is ArgumentException
                        or IndexOutOfRangeException
                        or NotSupportedException
                        or FormatException
            )
        {
            return null;
        }
    }

    private static IReadOnlyList<IPAddress> Addresses(
        List<DnsResourceRecord> records,
        DnsName owner,
        DnsResourceRecordTypeEnum type
    )
    {
        List<IPAddress> addresses = [];
        foreach (DnsResourceRecord record in records)
        {
            if (
                record.Class != DnsClassEnum.Internet
                || record.Name != owner
                || (type != DnsResourceRecordTypeEnum.Any && record.Type != type)
            )
                continue;

            // RFC 1035 §3.4.1 and RFC 3596 §2.2 require exactly 32 and 128 bits respectively.
            if (
                record
                is not (
                    { Type: DnsResourceRecordTypeEnum.A, Data.Length: 4 }
                    or { Type: DnsResourceRecordTypeEnum.Aaaa, Data.Length: 16 }
                )
            )
                continue;

            IPAddress address = new(record.Data);
            if (!addresses.Contains(address))
                addresses.Add(address);
            if (addresses.Count == MaxAddresses)
                break;
        }
        return addresses.AsReadOnly();
    }
}
