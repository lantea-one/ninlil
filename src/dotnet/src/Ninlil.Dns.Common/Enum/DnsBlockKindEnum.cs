using System.Runtime.Serialization;
using Ninlil.Common.Extension.Converter;
using Ninlil.Common.Serializer.Attribute;

// Define our namespace.
namespace Ninlil.Dns.Common.Enum;

/// <summary>
///     Identifies the policy that denied a query or removed addresses from the answer.
/// </summary>
[JsonConverter<EnumDescriptionJsonConverter<DnsBlockKindEnum>>]
public enum DnsBlockKindEnum
{
    /// <summary>A domain rule matched the queried name.</summary>
    [EnumMember(Value = "DomainList")]
    DomainList = 0,

    /// <summary>A domain rule matched an alias target.</summary>
    [EnumMember(Value = "CnameTarget")]
    CnameTarget = 1,

    /// <summary>An address in the answer matched a network list.</summary>
    [EnumMember(Value = "ResponseAddress")]
    ResponseAddress = 2,

    /// <summary>The source address matched a network list.</summary>
    [EnumMember(Value = "ClientSource")]
    ClientSource = 3,

    /// <summary>The client was paused.</summary>
    [EnumMember(Value = "ClientPause")]
    ClientPause = 4,

    /// <summary>The client group was paused.</summary>
    [EnumMember(Value = "GroupPause")]
    GroupPause = 5,

    /// <summary>A schedule applied to the client or its group.</summary>
    [EnumMember(Value = "Schedule")]
    Schedule = 6,

    /// <summary>Rebind protection removed a private address from an upstream reply.</summary>
    [EnumMember(Value = "Rebind")]
    Rebind = 7,

    /// <summary>The requested record type is disabled by the server's filtering policy.</summary>
    [EnumMember(Value = "QueryType")]
    QueryType = 8,
}
