// Define our namespace.
namespace Ninlil.Dns.Common.Wire.Records;

/// <summary>Converts master-file fields to and from one typed RDATA model independently of its wire codec.</summary>
public interface IDnsRecordPresentationCodec
{
    /// <summary>Parses raw fields, including quotes and escapes, resolving names relative to the current origin.</summary>
    IDnsRecordData Parse(IReadOnlyList<string> fields, DnsName origin);

    /// <summary>Formats the data as whitespace-separated fields with the given origin.</summary>
    string Format(IDnsRecordData data, DnsName origin);
}
