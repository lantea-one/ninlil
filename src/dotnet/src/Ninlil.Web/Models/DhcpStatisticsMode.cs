using System.Text.Json.Serialization;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Names the configured role of a DHCP protocol at startup.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DhcpStatisticsMode>))]
public enum DhcpStatisticsMode
{
    /// <summary>No DHCP listener is enabled at startup.</summary>
    Off,

    /// <summary>A local DHCP engine serves leases.</summary>
    Local,

    /// <summary>A relay forwards DHCP traffic upstream.</summary>
    Relay,
}
