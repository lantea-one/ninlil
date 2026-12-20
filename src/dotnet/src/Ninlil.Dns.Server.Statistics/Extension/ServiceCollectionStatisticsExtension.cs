using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Statistics.Extension;

/// <summary>
///     Registers the DNS statistics subscriber, writer and options for a server host.
/// </summary>
public static class ServiceCollectionStatisticsExtension
{
    /// <summary>
    ///     Binds the statistics settings and registers local collection and retention when enabled.
    ///     The host supplies a stable <see cref="IStatisticsNodeIdentity" /> and the storage repositories.
    ///     It also binds the query log's privacy options.
    /// </summary>
    public static IServiceCollection AddNinlilDnsServerStatistics(
        this IServiceCollection instance,
        IConfiguration configuration
    )
    {
        IConfigurationSection section = configuration.GetSection(StatisticsOptions.SectionName);
        instance
            .AddOptions<StatisticsOptions>()
            .Bind(section)
            .Validate(
                options => options.MaxKeysPerHour >= 0,
                "Statistics:MaxKeysPerHour must not be negative."
            )
            .Validate(
                options =>
                    options.MinuteRetention > TimeSpan.Zero
                    && options.HourlyRetention > TimeSpan.Zero,
                "Statistics retention durations must be positive."
            )
            .Validate(
                options =>
                    options.FlushInterval >= TimeSpan.FromMilliseconds(1)
                    && options.FlushInterval <= TimeSpan.FromMilliseconds(uint.MaxValue - 1),
                "Statistics:FlushInterval must fit the periodic timer range."
            )
            .ValidateOnStart();

        if (section.GetValue<bool?>(nameof(StatisticsOptions.Enable)) != false)
        {
            instance.AddDnsStatisticsCollection();
            instance.TryAddSingleton(TimeProvider.System);
            instance.AddSingleton(provider => new StatisticsWriter(
                provider.GetRequiredService<DnsStatisticsAccumulator>(),
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<IStatisticsNodeIdentity>(),
                provider.GetRequiredService<IOptions<StatisticsOptions>>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetRequiredService<ILogger<StatisticsWriter>>()
            ));
            instance.AddHostedService(provider => provider.GetRequiredService<StatisticsWriter>());
        }

        return instance;
    }

    /// <summary>
    ///     Registers the in-memory subscriber apart from its writer so the event-bus benchmark
    ///     can measure collection without writing to a database.
    /// </summary>
    public static IServiceCollection AddDnsStatisticsCollection(this IServiceCollection instance)
    {
        instance.AddSingleton<DnsStatisticsAccumulator>();
        instance.AddSingleton<
            IDnsServerEventSubscriber<DnsQueryAnsweredEvent>,
            DnsStatisticsSubscriber
        >();
        return instance;
    }
}
