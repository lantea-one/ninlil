using System.Runtime.Serialization;
using Ninlil.Common.Extension.Converter;
using Ninlil.Common.Serializer.Attribute;

// Define our namespace.
namespace Ninlil.Dns.Common.Enum;

/// <summary>
///     The filter checks that can deny a DNS query or its answer. A filter decision uses
///     this value to explain which input matched a block list.
/// </summary>
[JsonConverter<EnumDescriptionJsonConverter<DnsFilterMatchKindEnum>>]
public enum DnsFilterMatchKindEnum
{
    /// <summary>A domain list covers the queried name.</summary>
    [EnumMember(Value = "DomainList")]
    DomainList = 0,

    /// <summary>A domain list covers a CNAME target in the answer.</summary>
    [EnumMember(Value = "CnameTarget")]
    CnameTarget = 1,

    /// <summary>A response address list covers an address in the answer.</summary>
    [EnumMember(Value = "ResponseAddress")]
    ResponseAddress = 2,

    /// <summary>A client source list covers the address of the client.</summary>
    [EnumMember(Value = "ClientSource")]
    ClientSource = 3,
}
