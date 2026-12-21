using System.Buffers.Text;
using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>Answers multi-label address and reverse questions after authoritative zones and before upstream resolution.</summary>
public sealed class HostsFileQueryResolver(IHostsFileTableProvider tables) : IDnsQueryResolver
{
    private static readonly DnsName Ipv4Zone = DnsName.Parse("in-addr.arpa");
    private static readonly DnsName Ipv6Zone = DnsName.Parse("ip6.arpa");

    /// <inheritdoc/>
    public ValueTask<DnsQueryResolution> TryResolveAsync(
        DnsQueryContext context,
        CancellationToken stoppingToken = default
    )
    {
        DnsMessage request = context.Request;
        if (
            request.IsResponse
            || request.Opcode != DnsOpcodeEnum.Query
            || request.Questions.Count != 1
        )
            return ValueTask.FromResult(DnsQueryResolution.NotHandled);
        DnsQuestion q = request.Questions[0];
        if (q.Class != DnsClassEnum.Internet || q.Name.Labels.Count < 2)
            return ValueTask.FromResult(DnsQueryResolution.NotHandled);
        HostsFileTable table = tables.Current;
        IReadOnlyList<DnsResourceRecord> records;
        if (q.Type == DnsResourceRecordTypeEnum.Ptr)
        {
            IPAddress address = ReverseAddress(q.Name);
            DnsName target = address is null ? null : table.GetFirstName(address);
            if (target is null)
                return ValueTask.FromResult(DnsQueryResolution.NotHandled);
            records =
            [
                new(
                    q.Name,
                    q.Type,
                    q.Class,
                    table.TimeToLiveSeconds,
                    DnsRecordDataCodecRegistry.Encode(q.Type, new PtrRecordData(target))
                ),
            ];
        }
        else
        {
            var answer = HostsFileHostNameSource.Lookup(table, q.Name, q.Type);
            if (!answer.Exists)
                return ValueTask.FromResult(DnsQueryResolution.NotHandled);
            records = answer.Records;
        }
        DnsMessage reply = new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            RecursionDesired = request.RecursionDesired,
            CheckingDisabled = request.CheckingDisabled,
            Questions = [q],
            Answers = [.. records],
        };
        context.Outcome.SetSource(DnsAnswerSourceEnum.Server);
        return ValueTask.FromResult(DnsQueryResolution.Handled(reply));
    }

    private static IPAddress ReverseAddress(DnsName name)
    {
        var labels = name.Labels;
        // RFC 1035 §3.5 orders the four decimal address octets from least to most significant.
        if (
            labels.Count == 6
            && DnsNameComparer.Instance.Equals(new DnsNameSuffix(name, 4), Ipv4Zone)
        )
        {
            Span<byte> bytes = stackalloc byte[4];
            for (int index = 0; index < 4; index++)
            {
                byte[] label = labels[index];
                if (
                    label.Length is < 1 or > 3
                    || (label.Length > 1 && label[0] == '0')
                    || !Utf8Parser.TryParse(label, out byte octet, out int consumed)
                    || consumed != label.Length
                )
                    return null;
                bytes[3 - index] = octet;
            }
            return new IPAddress(bytes);
        }
        // RFC 3596 §2.5 gives each reversed hexadecimal nibble its own label.
        if (
            labels.Count == 34
            && DnsNameComparer.Instance.Equals(new DnsNameSuffix(name, 32), Ipv6Zone)
        )
        {
            Span<byte> bytes = stackalloc byte[16];
            for (int index = 0; index < 16; index++)
            {
                byte[] high = labels[31 - 2 * index],
                    low = labels[30 - 2 * index];
                if (
                    high.Length != 1
                    || low.Length != 1
                    || !Uri.IsHexDigit((char)high[0])
                    || !Uri.IsHexDigit((char)low[0])
                )
                    return null;
                bytes[index] = (byte)(
                    (Uri.FromHex((char)high[0]) << 4) | Uri.FromHex((char)low[0])
                );
            }
            return new IPAddress(bytes);
        }
        return null;
    }
}
