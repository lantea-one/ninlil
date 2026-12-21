using System.Runtime.Serialization;
using Ninlil.Common.Extension.Converter;
using Ninlil.Common.Serializer.Attribute;

// Define our namespace.
namespace Ninlil.Dhcp.Data.Abstractions.Enum;

/// <summary>Controls how DHCP registers a lease's host name when the requested DNS name is taken.</summary>
[JsonConverter<EnumDescriptionJsonConverter<DhcpHostNameConflictPolicyEnum>>]
public enum DhcpHostNameConflictPolicyEnum
{
    /// <summary>Leaves the existing DNS records in place and declines registration.</summary>
    [EnumMember(Value = "Refuse")]
    Refuse = 0,

    /// <summary>Attempts registration under a name with a stable per-client suffix.</summary>
    [EnumMember(Value = "AppendSuffix")]
    AppendSuffix = 1,
}
