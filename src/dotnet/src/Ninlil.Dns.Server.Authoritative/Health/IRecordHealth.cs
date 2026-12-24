using System.Net;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Health;

/// <summary>
///     Supplies the authoritative resolver with the latest local reachability status for an
///     address in a failover pool.
/// </summary>
public interface IRecordHealth
{
    /// <summary>Reports whether a fresh TCP health check succeeded for this address.</summary>
    /// <param name="address">The literal address stored in the record.</param>
    /// <returns>False if the target is unknown, unhealthy, or has no fresh result.</returns>
    bool IsHealthy(IPAddress address);
}
