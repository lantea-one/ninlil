using System.Globalization;
using System.Text;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire.Records;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire.MasterFile;

/// <summary>Exports a zone as a deterministic master file with the apex SOA first.</summary>
public static class MasterFileWriter
{
    /// <summary>Formats IN records under an absolute origin, preserving each TTL and exact RDATA.</summary>
    public static string Write(
        DnsName origin,
        IEnumerable<DnsResourceRecord> records,
        uint defaultTtl = 3600
    )
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(records);
        var output = new StringBuilder();
        output.Append("$ORIGIN ").Append(MasterFileText.FormatName(origin, null)).Append('\n');
        output
            .Append("$TTL ")
            .Append(defaultTtl.ToString(CultureInfo.InvariantCulture))
            .Append('\n');
        foreach (
            var record in records
                .OrderBy(record => record.Type != DnsResourceRecordTypeEnum.Soa)
                .ThenBy(record => record.Name.ToString(), StringComparer.OrdinalIgnoreCase)
                .ThenBy(record => record.Type)
                .ThenBy(record => record.TimeToLive)
                .ThenBy(
                    record => record.Data,
                    Comparer<byte[]>.Create((left, right) => left.AsSpan().SequenceCompareTo(right))
                )
        )
        {
            if (record.Class != DnsClassEnum.Internet)
                throw new ArgumentException("Only IN records can be exported.", nameof(records));
            output.Append(MasterFileText.FormatName(record.Name, origin));
            if (record.TimeToLive != defaultTtl)
                output.Append(' ').Append(record.TimeToLive.ToString(CultureInfo.InvariantCulture));
            output.Append(" IN ").Append(MasterFileText.TypeName(record.Type));
            string data = FormatData(record, origin);
            if (data.Length != 0)
                output.Append(' ').Append(data);
            output.Append('\n');
        }
        return output.ToString();
    }

    /// <summary>
    ///     Formats one record's data for zone export or display. Falls back to RFC 3597
    ///     hex when the presentation codec cannot preserve every octet.
    /// </summary>
    /// <param name="record">The decoded resource record.</param>
    /// <param name="origin">The zone origin for relative names. Omit it for absolute names.</param>
    public static string FormatData(DnsResourceRecord record, DnsName origin = null)
    {
        if (DnsRecordDataCodecRegistry.TryGetPresentationCodec(record.Type, out var codec))
        {
            try
            {
                var model = DnsRecordDataCodecRegistry.Decode(record.Type, record.Data);
                string text = codec.Format(model, origin);
                // A model can normalize case or discard flags and non-UTF-8 octets.
                // Only emit the friendly form when reparsing restores every byte.
                var parsed = codec.Parse(MasterFileText.Tokenize(text), origin);
                if (
                    record
                        .Data.AsSpan()
                        .SequenceEqual(DnsRecordDataCodecRegistry.Encode(record.Type, parsed))
                )
                    return text;
            }
            catch (Exception ex) when (MasterFileReader.IsDataError(ex))
            {
                // An unrepresentable typed value still has an RFC 3597 representation.
            }
        }
        return record.Data.Length == 0
            ? @"\# 0"
            : $@"\# {record.Data.Length} {Convert.ToHexString(record.Data)}";
    }
}
