using Microsoft.Extensions.Configuration;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Hygiene;

/// <summary>Applies replacement semantics to the rebind exemption list across configuration sources.</summary>
internal static class DnsHygieneOptionsBinding
{
    /// <summary>
    ///     Treats the highest-priority provider defining the list as its complete value.
    ///     The ordinary binder merges indexed children across providers, which can leave
    ///     exemptions active after an operator replaces the array with a shorter one.
    /// </summary>
    public static void ReplaceExemptDomains(DnsHygieneOptions options, IConfiguration configuration)
    {
        if (configuration is not IConfigurationRoot root)
            return;

        const string path =
            DnsHygieneOptions.SectionName
            + ":"
            + nameof(DnsHygieneOptions.RebindProtectionExemptDomains);

        foreach (IConfigurationProvider provider in root.Providers.Reverse())
        {
            string[] keys = provider
                .GetChildKeys([], path)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (keys.Length == 0 && !provider.TryGet(path, out _))
                continue;

            // JSON providers represent an empty array with a value at its path and no children.
            List<string> domains = [];
            foreach (string key in keys)
                if (
                    provider.TryGet(ConfigurationPath.Combine(path, key), out string domain)
                    && domain is not null
                )
                    domains.Add(domain);

            options.RebindProtectionExemptDomains = domains;
            return;
        }
    }
}
