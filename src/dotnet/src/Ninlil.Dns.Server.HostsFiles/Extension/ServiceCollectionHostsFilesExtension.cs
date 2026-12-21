using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles.Extension;

/// <summary>Shares the hosted loader's node-local snapshot between both DNS lookup paths and the status API.</summary>
public static class ServiceCollectionHostsFilesExtension
{
    /// <summary>Registers hosts answers after authoritative zones and before upstream resolvers.</summary>
    public static IServiceCollection AddNinlilDnsServerHostsFiles(
        this IServiceCollection instance,
        IConfiguration configuration
    )
    {
        var section = configuration.GetSection(HostsFilesOptions.SectionName);
        instance
            .AddOptions<HostsFilesOptions>()
            .Bind(section)
            .PostConfigure(options =>
            {
                if (configuration is IConfigurationRoot root)
                    ReplacePaths(options, root);
            })
            .Validate(
                options =>
                    options.Paths.Count <= 32
                    && options.Paths.All(path =>
                        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path)
                    ),
                "DnsServer:HostsFiles:Paths must contain at most 32 absolute paths."
            )
            .Validate(
                options => HostsFilesOptions.IsValidDomain(options.ExpandDomain),
                "Invalid hosts-file expansion domain."
            )
            .Validate(
                options =>
                    options.TimeToLiveSeconds is >= 1 and <= 86400
                    && options.PollInterval.TotalSeconds is >= 1 and <= 86400,
                "Hosts-file TTL and poll interval must be between one second and one day."
            )
            .ValidateOnStart();

        instance.AddSingleton<HostsFileLoader>();
        instance.AddSingleton<IHostsFileTableProvider>(services =>
            services.GetRequiredService<HostsFileLoader>()
        );
        instance.AddSingleton<IHostsFileStatusProvider>(services =>
            services.GetRequiredService<HostsFileLoader>()
        );
        instance.AddHostedService(services => services.GetRequiredService<HostsFileLoader>());
        instance.AddSingleton<IDnsQueryResolver, HostsFileQueryResolver>();
        instance.AddSingleton<ILocalHostNameSource, HostsFileHostNameSource>();
        return instance;
    }

    // Configuration merges arrays by index. An operator shortening or clearing Paths
    // must also remove any trailing paths supplied by a lower-priority JSON file.
    private static void ReplacePaths(HostsFilesOptions options, IConfigurationRoot root)
    {
        const string key = HostsFilesOptions.SectionName + ":Paths";
        foreach (IConfigurationProvider provider in root.Providers.Reverse())
        {
            string[] children = provider.GetChildKeys([], key).Distinct().ToArray();
            if (children.Length == 0 && !provider.TryGet(key, out _))
                continue;

            options.Paths = [];
            foreach (string child in children)
                if (provider.TryGet(key + ":" + child, out string path))
                    options.Paths.Add(path);
            return;
        }
    }
}
