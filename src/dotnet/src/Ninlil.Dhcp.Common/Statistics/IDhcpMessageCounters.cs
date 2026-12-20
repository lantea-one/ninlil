using Ninlil.Dhcp.Common.Enum;

// Define our namespace.
namespace Ninlil.Dhcp.Common.Statistics;

/// <summary>Receives message counts shared by local DHCP engines and relay agents on one node.</summary>
public interface IDhcpMessageCounters
{
    /// <summary>Records a handled DHCPv4 message and its reply if present.</summary>
    void RecordV4(Dhcpv4MessageTypeEnum received, Dhcpv4MessageTypeEnum? sent);

    /// <summary>Records a DHCPv4 relay outcome.</summary>
    void RecordV4Relay(DhcpRelayCountEnum kind);

    /// <summary>Records a handled DHCPv6 message and its reply if present.</summary>
    void RecordV6(Dhcpv6MessageTypeEnum received, Dhcpv6MessageTypeEnum? sent);

    /// <summary>Records a DHCPv6 relay outcome.</summary>
    void RecordV6Relay(DhcpRelayCountEnum kind);

    /// <summary>Reads and resets each counter atomically for the periodic statistics writer.</summary>
    DhcpMessageCountSnapshot Drain();
}
