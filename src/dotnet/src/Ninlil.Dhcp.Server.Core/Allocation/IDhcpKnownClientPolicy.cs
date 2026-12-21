using Ninlil.Dhcp.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Allocation;

/// <summary>Checks the admission policy before DHCP offers or confirms a lease in a restricted scope.</summary>
public interface IDhcpKnownClientPolicy
{
    /// <summary>Checks the scope reservation and the registry identity, including an identity linked to the same hardware.</summary>
    Task<bool> IsKnownAsync(
        DhcpScopeEntity scope,
        string clientIdentifier,
        CancellationToken stoppingToken
    );
}
