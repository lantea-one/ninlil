using System.Runtime.Serialization;
using Ninlil.Common.Extension.Converter;
using Ninlil.Common.Serializer.Attribute;

// Define our namespace.
namespace Ninlil.Dns.Common.Enum;

/// <summary>
///     Identifies the pause or schedule that blocks a DNS query in the client schedule check.
/// </summary>
[JsonConverter<EnumDescriptionJsonConverter<DnsClientScheduleMatchKindEnum>>]
public enum DnsClientScheduleMatchKindEnum
{
    /// <summary>The client has an active pause.</summary>
    [EnumMember(Value = "ClientPause")]
    ClientPause = 0,

    /// <summary>The client's group has an active pause.</summary>
    [EnumMember(Value = "GroupPause")]
    GroupPause = 1,

    /// <summary>A schedule assigned to the client or its group is active.</summary>
    [EnumMember(Value = "Schedule")]
    Schedule = 2,
}
