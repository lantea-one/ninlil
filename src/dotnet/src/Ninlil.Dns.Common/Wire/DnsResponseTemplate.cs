using System.Buffers.Binary;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire;

/// <summary>
///     This class keeps one encoding of a single-question response. Reuse requires the same
///     flags, exact question spelling, EDNS and immutable record contents. Each send gets
///     its own buffer, including when a stream queues it without making another copy.
/// </summary>
public sealed class DnsResponseTemplate
{
    private readonly byte[] _wire;
    private readonly DnsQuestion _question;
    private readonly DnsEdnsOptions _edns;
    private readonly DnsResourceRecord[] _records;
    private readonly int _answers;
    private readonly int _authority;
    private readonly List<int> _ttlOffsets = [];

    /// <summary>
    ///     This constructor captures a shaped reply before any per-client options or signature.
    /// </summary>
    /// <param name="response">A single-question reply without extended RCODE, options or TSIG.</param>
    public DnsResponseTemplate(DnsMessage response)
    {
        if (
            response.Questions.Count != 1
            || (ushort)response.ResponseCode > 15
            || response.Tsig is not null
            || response.Edns?.Options.Count > 0
        )
            throw new ArgumentException(
                "Expected a single question without extended RCODE, options or TSIG.",
                nameof(response)
            );

        _question = response.Questions[0];
        _edns = response.Edns;
        _answers = response.Answers.Count;
        _authority = response.AuthorityRecords.Count;
        _records =
        [
            .. response.Answers,
            .. response.AuthorityRecords,
            .. response.AdditionalRecords,
        ];
        _wire = DnsMessageWriter.Encode(response, _ttlOffsets);
    }

    /// <summary>
    ///     This method offers the writer a candidate encoding. The writer checks the final
    ///     message at send time, after any filtering or edits.
    /// </summary>
    /// <param name="response">The reply that may reuse this encoding.</param>
    public void AttachTo(DnsMessage response) => response.WireTemplate = this;

    internal byte[] TryWrite(DnsMessage response)
    {
        if (
            response.Tsig is not null
            || response.Edns != _edns
            || response.Edns?.Options.Count > 0
            || response.Questions.Count != 1
            || !Matches(response.Questions[0])
            || response.Answers.Count != _answers
            || response.AuthorityRecords.Count != _authority
            || response.AdditionalRecords.Count != _records.Length - _answers - _authority
            || (ushort)response.ResponseCode > 15
            || DnsMessageWriter.ComputeFlags(response, (byte)response.ResponseCode)
                != BinaryPrimitives.ReadUInt16BigEndian(_wire.AsSpan(2))
        )
            return null;

        byte[] reply = _wire.AsSpan().ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(reply, response.Id);
        int index = 0;
        return
            Patch(response.Answers, reply, ref index)
            && Patch(response.AuthorityRecords, reply, ref index)
            && Patch(response.AdditionalRecords, reply, ref index)
            ? reply
            : null;
    }

    private bool Matches(DnsQuestion question)
    {
        // DNS equality ignores ASCII case, but compression can point back to the question.
        if (
            question.Type != _question.Type
            || question.Class != _question.Class
            || question.Name.Labels.Count != _question.Name.Labels.Count
        )
            return false;

        for (int i = 0; i < question.Name.Labels.Count; i++)
            if (!question.Name.Labels[i].AsSpan().SequenceEqual(_question.Name.Labels[i]))
                return false;
        return true;
    }

    private bool Patch(List<DnsResourceRecord> section, byte[] reply, ref int index)
    {
        foreach (DnsResourceRecord record in section)
        {
            DnsResourceRecord original = _records[index];
            // RDATA is exposed as a byte array. Compare to the snapshot on the wire, even
            // when the caller still holds the same record. TTL precedes RDLENGTH and RDATA.
            int dataOffset = _ttlOffsets[index] + sizeof(uint) + sizeof(ushort);
            if (
                !ReferenceEquals(record.Name, original.Name)
                || record.Type != original.Type
                || record.Class != original.Class
                || !record
                    .Data.AsSpan()
                    .SequenceEqual(_wire.AsSpan(dataOffset, original.Data.Length))
            )
                return false;

            BinaryPrimitives.WriteUInt32BigEndian(
                reply.AsSpan(_ttlOffsets[index++]),
                record.TimeToLive
            );
        }
        return true;
    }
}
