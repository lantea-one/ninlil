// Define our namespace.
namespace Ninlil.Dns.Server.Statistics;

/// <summary>Identifies the configured role of a DHCP protocol on this node.</summary>
public enum DhcpProtocolModeEnum
{
    /// <summary>The listener is disabled at startup.</summary>
    Off,

    /// <summary>The listener uses the local lease engine.</summary>
    Local,

    /// <summary>The listener forwards messages to an upstream server.</summary>
    Relay,
}

/// <summary>Resolves the node's startup DHCP modes for statistics sampling and queries.</summary>
public sealed class DhcpProtocolModeResolver(
    bool v4Enabled,
    bool v4RelayEnabled,
    bool v6Enabled,
    bool v6RelayEnabled
)
{
    /// <summary>The configured DHCPv4 mode.</summary>
    public DhcpProtocolModeEnum V4 { get; } = Resolve(v4Enabled, v4RelayEnabled);

    /// <summary>The configured DHCPv6 mode.</summary>
    public DhcpProtocolModeEnum V6 { get; } = Resolve(v6Enabled, v6RelayEnabled);

    private static DhcpProtocolModeEnum Resolve(bool enabled, bool relayEnabled) =>
        !enabled ? DhcpProtocolModeEnum.Off
        : relayEnabled ? DhcpProtocolModeEnum.Relay
        : DhcpProtocolModeEnum.Local;
}
