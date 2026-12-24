// Define our namespace.
namespace Ninlil.Web.History;

/// <summary>Stable codes shared by the host log adapter and the server history viewer.</summary>
public enum ServerEvent
{
    /// <summary>The server started.</summary>
    HostStarted,

    /// <summary>The server is stopping.</summary>
    HostStopping,

    /// <summary>Cluster warning.</summary>
    ClusterWarning,

    /// <summary>Cluster error.</summary>
    ClusterError,

    /// <summary>Forwarder warning.</summary>
    ForwarderWarning,

    /// <summary>Forwarder error.</summary>
    ForwarderError,

    /// <summary>DNS warning.</summary>
    DnsWarning,

    /// <summary>DNS error.</summary>
    DnsError,

    /// <summary>DHCP warning.</summary>
    DhcpWarning,

    /// <summary>DHCP error.</summary>
    DhcpError,

    /// <summary>Web host warning.</summary>
    WebWarning,

    /// <summary>Web host error.</summary>
    WebError,
}

/// <summary>Translates known event codes into operator messages without rendering stored log values.</summary>
internal static class ServerEventMessages
{
    internal static string Describe(string code) =>
        code switch
        {
            nameof(ServerEvent.HostStarted) => "The server started.",
            nameof(ServerEvent.HostStopping) => "The server is stopping.",
            nameof(ServerEvent.ClusterWarning) =>
                "Cluster warning. See the host log at this time for details.",
            nameof(ServerEvent.ClusterError) =>
                "Cluster error. See the host log at this time for details.",
            nameof(ServerEvent.ForwarderWarning) =>
                "Forwarder warning. See the host log at this time for details.",
            nameof(ServerEvent.ForwarderError) =>
                "Forwarder error. See the host log at this time for details.",
            nameof(ServerEvent.DnsWarning) =>
                "DNS warning. See the host log at this time for details.",
            nameof(ServerEvent.DnsError) => "DNS error. See the host log at this time for details.",
            nameof(ServerEvent.DhcpWarning) =>
                "DHCP warning. See the host log at this time for details.",
            nameof(ServerEvent.DhcpError) =>
                "DHCP error. See the host log at this time for details.",
            nameof(ServerEvent.WebWarning) =>
                "Web host warning. See the host log at this time for details.",
            nameof(ServerEvent.WebError) =>
                "Web host error. See the host log at this time for details.",
            _ => "Unrecognized server event.",
        };
}
