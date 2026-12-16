using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

// Define our namespace.
namespace Ninlil.Common.Valkey.Extension;

/// <summary>
///     Registers Valkey options, a health check, and the optional connection used by Ninlil features.
/// </summary>
public static class ServiceCollectionValkeyExtension
{
    /// <summary>
    ///     Adds the <c>valkey</c> health check and enables the background connection only when a
    ///     connection string is configured.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configuration">The host configuration containing the Valkey section.</param>
    /// <returns>The service collection for further registrations.</returns>
    public static IServiceCollection AddValkey(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        IConfigurationSection section = configuration.GetSection(ValkeyOptions.SectionName);
        services.Configure<ValkeyOptions>(section);
        services.AddSingleton<IValkeyWindowCounter, ValkeyWindowCounter>();
        services.AddHealthChecks().AddCheck<ValkeyHealthCheck>("valkey");

        if (!string.IsNullOrWhiteSpace(section[nameof(ValkeyOptions.ConnectionString)]))
        {
            services.AddSingleton<IValkeyConnection, ValkeyConnection>();
            services.AddHostedService(provider =>
                (ValkeyConnection)provider.GetRequiredService<IValkeyConnection>()
            );
        }

        return services;
    }
}
