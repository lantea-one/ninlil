using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

// Define our namespace.
namespace Ninlil.Common.Valkey;

/// <summary>
///     Reports the optional Valkey connection in the host's health report without sending a
///     command to the server.
/// </summary>
internal sealed class ValkeyHealthCheck(IServiceProvider services) : IHealthCheck
{
    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken stoppingToken = default
    )
    {
        IValkeyConnection connection = services.GetService<IValkeyConnection>();
        return Task.FromResult(
            connection switch
            {
                null => HealthCheckResult.Healthy("Valkey is disabled."),
                { IsConnected: true } => HealthCheckResult.Healthy("Connected to Valkey."),
                _ => HealthCheckResult.Degraded("The Valkey connection is unavailable."),
            }
        );
    }
}
