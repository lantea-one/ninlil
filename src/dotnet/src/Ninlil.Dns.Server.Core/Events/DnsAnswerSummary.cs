using System.Globalization;
using System.Text;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Events;

/// <summary>
///     Formats a bounded preview of the final Answer section for query-log subscribers.
///     The pipeline stops reading records as soon as the preview fills, even for a large RRset.
/// </summary>
internal static class DnsAnswerSummary
{
    private const int Limit = 512;

    /// <summary>Returns presentation text or null when there are no records safe to include.</summary>
    public static string Format(List<DnsResourceRecord> answers)
    {
        if (answers.Count == 0)
            return null;

        StringBuilder text = new();
        foreach (DnsResourceRecord record in answers)
        {
            // Negotiation tokens and authenticators must never reach the log or a broker.
            if (record.Type is DnsResourceRecordTypeEnum.TKey or DnsResourceRecordTypeEnum.Tsig)
                continue;

            if (text.Length > 0)
                text.Append('\n');

            string recordClass = record.Class switch
            {
                DnsClassEnum.Internet => "IN",
                DnsClassEnum.Chaos => "CH",
                DnsClassEnum.Hesiod => "HS",
                DnsClassEnum.None => "NONE",
                DnsClassEnum.Any => "ANY",
                _ => $"CLASS{(ushort)record.Class}",
            };
            string type = Enum.IsDefined(record.Type)
                ? record.Type.ToString().ToUpperInvariant()
                : $"TYPE{(ushort)record.Type}";
            text.Append(
                CultureInfo.InvariantCulture,
                $"{record.Name} {record.TimeToLive} {recordClass} {type} "
            );
            if (text.Length < Limit)
                AppendData(text, record);
            if (text.Length >= Limit)
            {
                text.Length = Limit;
                break;
            }
        }

        return text.Length == 0 ? null : text.ToString();
    }

    private static void AppendData(StringBuilder text, DnsResourceRecord record)
    {
        byte[] data = record.Data;
        if (record.Type == DnsResourceRecordTypeEnum.Txt)
        {
            int start = text.Length;
            if (TryAppendText(text, data))
                return;
            text.Length = start;
        }

        // Even the two names in an SOA fit in 530 octets. Do not decode unbounded
        // opaque data just to render the first few hundred characters.
        if (
            data.Length <= 530
            && record.Type
                is DnsResourceRecordTypeEnum.A
                    or DnsResourceRecordTypeEnum.Aaaa
                    or DnsResourceRecordTypeEnum.Cname
                    or DnsResourceRecordTypeEnum.NS
                    or DnsResourceRecordTypeEnum.Dname
                    or DnsResourceRecordTypeEnum.Ptr
                    or DnsResourceRecordTypeEnum.MX
                    or DnsResourceRecordTypeEnum.Srv
                    or DnsResourceRecordTypeEnum.Soa
        )
        {
            try
            {
                string value = DnsRecordDataCodecRegistry.Decode(record.Type, data) switch
                {
                    ARecordData a when data.Length == 4 => a.Address.ToString(),
                    AaaaRecordData a when data.Length == 16 => a.Address.ToString(),
                    CnameRecordData alias => alias.Target.ToString(),
                    DnameRecordData alias => alias.Target.ToString(),
                    NsRecordData ns => ns.NameServer.ToString(),
                    PtrRecordData ptr => ptr.Target.ToString(),
                    MxRecordData mx => FormattableString.Invariant(
                        $"{mx.Preference} {mx.Exchange}"
                    ),
                    SrvRecordData srv => FormattableString.Invariant(
                        $"{srv.Priority} {srv.Weight} {srv.Port} {srv.Target}"
                    ),
                    SoaRecordData soa => FormattableString.Invariant(
                        $"{soa.PrimaryNameServer} {soa.ResponsiblePersonMailbox} {soa.Serial} {soa.RefreshSeconds} {soa.RetrySeconds} {soa.ExpireSeconds} {soa.MinimumTtlSeconds}"
                    ),
                    _ => null,
                };
                if (value is not null)
                {
                    text.Append(value);
                    return;
                }
            }
            catch (Exception error)
                when (error
                        is ArgumentException
                            or IndexOutOfRangeException
                            or NotSupportedException
                            or FormatException
                )
            {
                // An opaque or malformed upstream record must not stop delivery of the reply.
            }
        }

        // RFC 3597 §5 generic RDATA presentation, including the original octet count.
        text.Append(CultureInfo.InvariantCulture, $"\\# {data.Length} ");
        int bytes = Math.Min(data.Length, Math.Max(0, Limit - text.Length + 1) / 2);
        text.Append(Convert.ToHexString(data.AsSpan(0, bytes)));
    }

    private static bool TryAppendText(StringBuilder text, ReadOnlySpan<byte> data)
    {
        // TXT strings are octets. Escape control bytes so they cannot introduce a new record.
        while (!data.IsEmpty && text.Length < Limit)
        {
            int length = data[0];
            if (length >= data.Length)
                return false;
            text.Append('"');
            foreach (byte value in data.Slice(1, length))
            {
                if (text.Length >= Limit)
                    return true;
                if (value is < 32 or > 126)
                    text.Append(CultureInfo.InvariantCulture, $"\\{value:D3}");
                else
                {
                    if (value is (byte)'"' or (byte)'\\')
                        text.Append('\\');
                    text.Append((char)value);
                }
            }
            text.Append('"');
            data = data[(length + 1)..];
            if (!data.IsEmpty)
                text.Append(' ');
        }
        return true;
    }
}
