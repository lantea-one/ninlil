using System.Text.Json.Serialization;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Selects the keys ranked by query count.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DnsStatisticsTopKind>))]
public enum DnsStatisticsTopKind
{
    /// <summary>All queried domains.</summary>
    Domain,

    /// <summary>Domains blocked by policy.</summary>
    BlockedDomain,

    /// <summary>Client addresses or anonymized subnets.</summary>
    Client,
}
