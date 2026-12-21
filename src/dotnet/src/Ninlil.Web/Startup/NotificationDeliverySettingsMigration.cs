using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Ninlil.Common.Configuration;
using Ninlil.Dns.Common.IO;
using Ninlil.Dns.Server.Notifications;
using Ninlil.Web.Configuration;

// Define our namespace.
namespace Ninlil.Web.Startup;

/// <summary>
///     Moves the legacy delivery section in Ninlil's runtime file before options are bound.
///     Other configuration sources retain their contents and receive a startup warning when they
///     supply retired delivery settings.
/// </summary>
internal static class NotificationDeliverySettingsMigration
{
    private const string LegacySection = "DnsServer:Webhooks:Delivery";
    private const string CurrentSection = NotificationDeliveryOptions.SectionName;

    private static readonly string[] LegacyKeys =
    [
        nameof(NotificationDeliveryOptions.RequestTimeout),
        nameof(NotificationDeliveryOptions.InitialRetryDelay),
        nameof(NotificationDeliveryOptions.MaxRetryDelay),
        nameof(NotificationDeliveryOptions.SweepInterval),
        nameof(NotificationDeliveryOptions.AttemptRetentionPeriod),
    ];

    private static readonly Dictionary<string, string> ReplacementVariables =
        LegacyKeys.ToDictionary(
            key =>
                NinlilEnvironmentVariableNaming.ToEnvironmentVariableName($"{LegacySection}:{key}"),
            key =>
                NinlilEnvironmentVariableNaming.ToEnvironmentVariableName(
                    $"{CurrentSection}:{key}"
                ),
            StringComparer.OrdinalIgnoreCase
        );

    /// <summary>
    ///     Moves saved settings in one atomic replacement, preserving the current value if both
    ///     sections define it. A file without the legacy section receives no write.
    /// </summary>
    internal static async Task<bool> MigrateRuntimeFileAsync(string path)
    {
        SemaphoreSlim fileLock = AtomicFile.GetPathLock(path);
        await fileLock.WaitAsync();
        try
        {
            JsonObject root = await RuntimeConfigurationFileReader.ReadRootAsync(path);
            string dnsKey = FindProperty(root, "DnsServer");
            JsonObject dns = dnsKey is null ? null : root[dnsKey] as JsonObject;
            string webhooksKey = FindProperty(dns, "Webhooks");
            JsonObject webhooks = webhooksKey is null ? null : dns[webhooksKey] as JsonObject;
            string deliveryKey = FindProperty(webhooks, "Delivery");
            if (deliveryKey is null)
                return false;

            if (webhooks[deliveryKey] is not JsonObject oldDelivery)
                throw new InvalidDataException($"'{LegacySection}' must be a JSON object.");

            // The settings writer uses canonical casing for the sections and fields it updates.
            // Normalize those names so a later save cannot add a case-variant duplicate.
            dns = GetOrCreateCanonicalObject(root, "DnsServer");
            JsonObject notifications = GetOrCreateCanonicalObject(dns, "Notifications");
            JsonObject delivery = GetOrCreateCanonicalObject(notifications, "Delivery");

            foreach ((string key, JsonNode value) in oldDelivery)
            {
                if (FindProperty(delivery, key) is null)
                    delivery[key] = value?.DeepClone();
            }

            foreach (string key in LegacyKeys)
            {
                string existing = FindProperty(delivery, key);
                if (existing is not null && existing != key)
                    RenameProperty(delivery, existing, key);
            }

            webhooks.Remove(deliveryKey);
            if (webhooks.Count == 0)
                dns.Remove(webhooksKey);

            await AtomicFile.WriteAllBytesAsync(
                path,
                JsonSerializer.SerializeToUtf8Bytes(
                    root,
                    new JsonSerializerOptions { WriteIndented = true }
                ),
                AtomicFilePermissions.PreserveExisting
            );
            return true;
        }
        finally
        {
            fileLock.Release();
        }
    }

    /// <summary>
    ///     Identifies names covered by the specific startup warning so they are omitted from the
    ///     general unknown-variable warning.
    /// </summary>
    internal static bool IsRetiredVariable(string name) => ReplacementVariables.ContainsKey(name);

    /// <summary>
    ///     Reports the file move once and logs a single warning for the retired names still set
    ///     in the process environment or loaded configuration. The warning contains no values.
    /// </summary>
    internal static void LogStartup(
        ILogger logger,
        bool migrated,
        string runtimePath,
        IConfiguration configuration
    )
    {
        if (migrated)
            logger.LogInformation(
                "Moved {OldSection} to {NewSection} in runtime settings file '{RuntimePath}'.",
                LegacySection,
                CurrentSection,
                runtimePath
            );

        IDictionary environment = Environment.GetEnvironmentVariables();
        HashSet<string> environmentNames = new(
            environment.Keys.Cast<string>(),
            StringComparer.OrdinalIgnoreCase
        );
        List<string> renames = [];

        foreach ((string oldName, string newName) in ReplacementVariables)
        {
            if (environmentNames.Contains(oldName))
                renames.Add($"'{oldName}' to '{newName}'");
        }

        HashSet<string> configuredKeys = new(
            configuration.GetSection(LegacySection).GetChildren().Select(child => child.Key),
            StringComparer.OrdinalIgnoreCase
        );
        foreach (string key in LegacyKeys)
        {
            if (configuredKeys.Contains(key))
                renames.Add($"'{LegacySection}:{key}' to '{CurrentSection}:{key}'");
        }

        if (renames.Count > 0)
            logger.LogWarning(
                "Retired notification delivery settings were ignored. Rename {SettingRenames}.",
                string.Join(", ", renames)
            );
    }

    private static string FindProperty(JsonObject section, string key)
    {
        string match = null;
        if (section is null)
            return null;

        foreach (string name in section.Select(property => property.Key))
        {
            if (!string.Equals(name, key, StringComparison.OrdinalIgnoreCase))
                continue;
            if (match is not null)
                throw new InvalidDataException($"More than one JSON property matches '{key}'.");
            match = name;
        }

        return match;
    }

    private static JsonObject GetOrCreateCanonicalObject(JsonObject parent, string key)
    {
        string existing = FindProperty(parent, key);
        if (existing is null)
        {
            JsonObject created = new();
            parent[key] = created;
            return created;
        }

        if (parent[existing] is not JsonObject section)
            throw new InvalidDataException($"'{key}' must be a JSON object.");

        if (existing != key)
            RenameProperty(parent, existing, key);

        return section;
    }

    private static void RenameProperty(JsonObject parent, string existing, string canonical)
    {
        JsonNode node = parent[existing];
        parent.Remove(existing);
        parent[canonical] = node;
    }
}
