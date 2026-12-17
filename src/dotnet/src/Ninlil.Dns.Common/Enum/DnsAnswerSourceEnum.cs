using System.Runtime.Serialization;
using Ninlil.Common.Extension.Converter;
using Ninlil.Common.Serializer.Attribute;

// Define our namespace.
namespace Ninlil.Dns.Common.Enum;

/// <summary>
///     Identifies how Ninlil produced the final response recorded by an answered-query event.
/// </summary>
[JsonConverter<EnumDescriptionJsonConverter<DnsAnswerSourceEnum>>]
public enum DnsAnswerSourceEnum
{
    /// <summary>The server generated a protocol or policy response.</summary>
    [EnumMember(Value = "Server")]
    Server = 0,

    /// <summary>A hosted zone answered the request.</summary>
    [EnumMember(Value = "Authoritative")]
    Authoritative = 1,

    /// <summary>A cached answer satisfied the lookup.</summary>
    [EnumMember(Value = "Cache")]
    Cache = 2,

    /// <summary>A configured forwarder supplied the answer.</summary>
    [EnumMember(Value = "Forwarder")]
    Forwarder = 3,

    /// <summary>The recursive resolver performed the lookup.</summary>
    [EnumMember(Value = "Recursive")]
    Recursive = 4,

    /// <summary>A configured rewrite supplied or replaced the answer.</summary>
    [EnumMember(Value = "Rewrite")]
    Rewrite = 5,

    /// <summary>A filter, pause or schedule denied the query or its answer.</summary>
    [EnumMember(Value = "Blocked")]
    Blocked = 6,

    /// <summary>A transfer request completed over a stream transport.</summary>
    [EnumMember(Value = "ZoneTransfer")]
    ZoneTransfer = 7,
}
