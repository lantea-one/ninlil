using Ninlil.Dns.Common.Wire.Records;
using Rr = Ninlil.Dns.Common.Enum.DnsResourceRecordTypeEnum;

// Define our namespace.
namespace Ninlil.Dns.Common.Wire.MasterFile;

/// <summary>Adapts each registered zone type to the field grammar for its record family.</summary>
internal sealed class RecordPresentationCodec(Rr type) : IDnsRecordPresentationCodec
{
    private readonly bool service = type is Rr.Svcb or Rr.Https or Rr.Loc;
    private readonly bool security =
        type
        is Rr.DS
            or Rr.Cds
            or Rr.DnsKey
            or Rr.CdnsKey
            or Rr.Tlsa
            or Rr.SmimeA
            or Rr.SshFp
            or Rr.Cert
            or Rr.OpenPgpKey
            or Rr.IpSecKey
            or Rr.RrSig
            or Rr.Nsec
            or Rr.Nsec3
            or Rr.Nsec3Param;

    /// <inheritdoc/>
    public IDnsRecordData Parse(IReadOnlyList<string> fields, DnsName origin) =>
        service ? ServicePresentation.Parse(type, fields, origin)
        : security ? SecurityPresentation.Parse(type, fields, origin)
        : CommonPresentation.Parse(type, fields, origin);

    /// <inheritdoc/>
    public string Format(IDnsRecordData data, DnsName origin) =>
        service ? ServicePresentation.Format(type, data, origin)
        : security ? SecurityPresentation.Format(type, data, origin)
        : CommonPresentation.Format(type, data, origin);
}
