using System.Runtime.Serialization;
using Ninlil.Common.Extension.Converter;
using Ninlil.Common.Serializer.Attribute;

// Define our namespace.
namespace Ninlil.Dns.Common.Enum;

/// <summary>
///     Selects how the notification engine delivers a channel's events.
/// </summary>
[JsonConverter<EnumDescriptionJsonConverter<NotificationChannelKindEnum>>]
public enum NotificationChannelKindEnum
{
    /// <summary>Delivers events by HTTP POST.</summary>
    [EnumMember(Value = "Webhook")]
    Webhook = 0,

    /// <summary>Delivers events by e-mail.</summary>
    [EnumMember(Value = "Email")]
    Email = 1,
}
