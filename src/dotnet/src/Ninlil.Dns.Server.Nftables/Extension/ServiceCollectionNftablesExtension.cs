using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Nftables.Extension;

/// <summary>Registers the node-local writer and its answer subscriber together on supported hosts.</summary>
public static class ServiceCollectionNftablesExtension
{
    /// <summary>
    ///     When enabled on 64-bit Linux, snapshot the local rules at startup. No event
    ///     handling, address capture or native socket is needed on other hosts.
    /// </summary>
    public static IServiceCollection AddNinlilDnsServerNftables(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        if (!OperatingSystem.IsLinux() || !Environment.Is64BitProcess)
            return services;

        IConfigurationSection section = configuration.GetSection(NftablesOptions.SectionName);
        if (!section.GetValue<bool>(nameof(NftablesOptions.Enable)))
            return services;

        NftablesOptions options = new()
        {
            Enable = true,
            Rules = ReadRules(configuration, section),
        };
        if (options.Rules is not { Length: > 0 } || !options.Rules.All(IsValidRule))
            throw new OptionsValidationException(
                nameof(NftablesOptions),
                typeof(NftablesOptions),
                [
                    "DnsServer:Nftables:Rules requires an exact domain, table, and at least one set compatible with the table family (inet, ip or ip6).",
                ]
            );

        // An inet set has a single key width even when several domains share it.
        HashSet<NftablesTarget> ipv4 = options
            .Rules.Where(r => !string.IsNullOrEmpty(r.IPv4Set))
            .Select(r => new NftablesTarget(r.Family, r.Table, r.IPv4Set))
            .ToHashSet();
        if (options.Rules.Any(r => ipv4.Contains(new NftablesTarget(r.Family, r.Table, r.IPv6Set))))
            throw new OptionsValidationException(
                nameof(NftablesOptions),
                typeof(NftablesOptions),
                ["DnsServer:Nftables:Rules cannot use the same set for IPv4 and IPv6."]
            );

        services.AddSingleton<NftablesWriter>();
        services.AddHostedService(provider => provider.GetRequiredService<NftablesWriter>());
        services.AddSingleton(provider => new NftablesSubscriber(
            options,
            provider.GetRequiredService<NftablesWriter>()
        ));
        services.AddSingleton<IDnsAnswerAddressPolicy>(provider =>
            provider.GetRequiredService<NftablesSubscriber>()
        );
        services.AddSingleton<IDnsServerEventSubscriber<DnsQueryAnsweredEvent>>(provider =>
            provider.GetRequiredService<NftablesSubscriber>()
        );
        return services;
    }

    private static NftablesRule[] ReadRules(
        IConfiguration configuration,
        IConfigurationSection section
    )
    {
        if (configuration is not IConfigurationRoot root)
            return section.Get<NftablesOptions>().Rules;

        // The default binder overlays array indices. A replacement domain must never
        // inherit an omitted destination or a trailing rule from a lower priority file.
        const string path = NftablesOptions.SectionName + ":" + nameof(NftablesOptions.Rules);
        foreach (IConfigurationProvider provider in root.Providers.Reverse())
        {
            string[] keys = provider
                .GetChildKeys([], path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (keys.Length == 0 && !provider.TryGet(path, out _))
                continue;

            List<NftablesRule> rules = [];
            foreach (string key in keys)
            {
                string Read(string field) =>
                    provider.TryGet(ConfigurationPath.Combine(path, key, field), out string value)
                        ? value
                        : null;
                rules.Add(
                    new NftablesRule
                    {
                        Domain = Read(nameof(NftablesRule.Domain)),
                        Table = Read(nameof(NftablesRule.Table)),
                        Family = Read(nameof(NftablesRule.Family)) ?? "inet",
                        IPv4Set = Read(nameof(NftablesRule.IPv4Set)),
                        IPv6Set = Read(nameof(NftablesRule.IPv6Set)),
                    }
                );
            }
            return [.. rules];
        }
        return [];
    }

    internal static bool IsValidRule(NftablesRule rule)
    {
        if (
            rule is null
            || string.IsNullOrEmpty(rule.Domain)
            || !rule.Domain.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
            || !DnsName.TryParse(rule.Domain, out DnsName domain)
            || domain.IsRoot
            || !IsIdentifier(rule.Table)
        )
            return false;

        bool v4 = !string.IsNullOrEmpty(rule.IPv4Set);
        bool v6 = !string.IsNullOrEmpty(rule.IPv6Set);
        return (v4 || v6)
            && (!v4 || (rule.Family is "inet" or "ip" && IsIdentifier(rule.IPv4Set)))
            && (!v6 || (rule.Family is "inet" or "ip6" && IsIdentifier(rule.IPv6Set)))
            && rule.IPv4Set != rule.IPv6Set;
    }

    private static bool IsIdentifier(string name) =>
        name is { Length: > 0 and < 256 }
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');
}
