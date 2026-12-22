using Microsoft.Extensions.Configuration;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Ra;

/// <summary>
/// Keeps the prefix and interface lists from the last configuration source defining each one.
/// The default binder merges array indices across sources, which can bring a removed prefix
/// back into the next advertisement when a runtime file replaces a longer list.
/// </summary>
internal static class RaPrefixOptionsBinding
{
    /// <summary>Restores whole-list replacement and the distinction between inheritance and an empty list.</summary>
    public static void Apply(RaOptions options, IConfiguration configuration)
    {
        if (configuration is not IConfigurationRoot root)
            return;

        using var lists = new ConfigurationManager();
        if (CopyList(root, lists, nameof(RaOptions.Prefixes)))
            options.Prefixes =
                lists.GetSection(nameof(RaOptions.Prefixes)).Get<List<RaAdvertisedPrefixOptions>>()
                ?? [];

        if (!CopyList(root, lists, nameof(RaOptions.InterfaceOverrides)))
            return;

        options.InterfaceOverrides = [];
        foreach (
            var section in lists.GetSection(nameof(RaOptions.InterfaceOverrides)).GetChildren()
        )
        {
            var entry = section.Get<RaInterfaceOverrideOptions>();
            if (entry is null)
                continue;
            // The JSON provider represents [] by an empty string. A missing or null value
            // inherits shared prefixes. The binder alone leaves both lists null.
            if (section[nameof(RaInterfaceOverrideOptions.Prefixes)] == string.Empty)
                entry.Prefixes = [];
            options.InterfaceOverrides.Add(entry);
        }
    }

    private static bool CopyList(IConfigurationRoot root, IConfiguration destination, string name)
    {
        string path = ConfigurationPath.Combine(RaOptions.SectionName, name);
        foreach (IConfigurationProvider source in root.Providers.Reverse())
        {
            if (!source.TryGet(path, out _) && !source.GetChildKeys([], path).Any())
                continue;
            Copy(source, path, name);
            return true;
        }
        return false;

        void Copy(IConfigurationProvider source, string from, string to)
        {
            if (source.TryGet(from, out string value))
                destination[to] = value;
            foreach (
                string key in source
                    .GetChildKeys([], from)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
            )
                Copy(
                    source,
                    ConfigurationPath.Combine(from, key),
                    ConfigurationPath.Combine(to, key)
                );
        }
    }
}
