using Ninlil.Dhcp.Common.Enum;

// Define our namespace.
namespace Ninlil.Dhcp.Common.Statistics;

/// <summary>Identifies how a relay handled a datagram for the statistics writer.</summary>
public enum DhcpRelayCountEnum
{
    /// <summary>The relay forwarded a request upstream.</summary>
    RequestForwarded,

    /// <summary>The relay forwarded a reply downstream.</summary>
    ReplyForwarded,

    /// <summary>The relay discarded the message.</summary>
    Dropped,
}
