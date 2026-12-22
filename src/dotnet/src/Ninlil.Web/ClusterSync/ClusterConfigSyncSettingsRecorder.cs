using System.Text.Json;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Cluster.Options;
using Ninlil.Dns.Server.Core.ClusterSync;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Presets;

// Define our namespace.
namespace Ninlil.Web.ClusterSync;

/// <summary>
///     This class is the sending side of cluster sync for settings sections. The settings
///     controllers that sync across a cluster (<c>EventBrokerSettingsController</c>,
///     <c>RateLimitingSettingsController</c>, <c>DnsCookieSettingsController</c>,
///     <c>ReverseProxySettingsController</c>, <c>RewriteSettingsController</c> and
///     <c>DhcpSettingsController</c> for shared RA prefixes) call it, as
///     does <c>SafeSearchController</c> when it turns the rewrite engine on, after merging a
///     write into the runtime configuration file with <c>PresetConfigurationFileApplier</c>. It records the section's
///     last-write-wins state (<see cref="ClusterSyncedSettingsStateEntity" />) and publishes a
///     <see cref="ClusterConfigSettingsChangedEvent" />, which
///     <c>SettingsClusterSyncEventSubscriber</c> forwards to every peer, where
///     <see cref="SettingsClusterConfigSyncApplier" /> applies it. It is registered as a scoped
///     service in <c>Program.cs</c>.
///     <para>
///         <b>Every synced key is catalogued.</b> A live envelope carries only the keys one write
///         changed, so nothing but <see cref="ClusterSyncedSettingsCatalog" /> says which keys a
///         section syncs. <see cref="SettingsClusterConfigSyncSource" /> reads that catalogue to
///         send a section whole to a node that joins later, so
///         <see cref="RecordAndPublishAsync" /> throws an <see cref="InvalidOperationException" />
///         for a section or key that is not in it.
///     </para>
///     <para>
///         <b>Secrets travel in the clear, on the cluster channel only.</b> A secret setting (see
///         <see cref="Ninlil.Web.Configuration.ConfigurationSecretSettings" />) is sent as the
///         plaintext the operator entered, because a Data Protection payload opens only with the
///         key ring of the node that made it. The payload goes over the TLS and TSIG protected
///         cluster channel, like the TOTP secrets of synced users, and
///         <see cref="ClusterConfigSettingsChangedEvent" /> never crosses the message broker.
///         Callers pass the values as the operator entered them, not as written to the file. Each
///         receiving node encrypts the secret with its own key ring before it writes the file.
///         <see cref="SettingsClusterConfigSyncSource" /> sends a secret the same way when a
///         backfill sends a section whole.
///     </para>
/// </summary>
/// <param name="stateRepository">Reads and writes the sync state of a section.</param>
/// <param name="unitOfWork">Commits the state write.</param>
/// <param name="clusterOptions">The cluster settings, read for this node's id.</param>
/// <param name="eventPublisher">Publishes the <see cref="ClusterConfigSettingsChangedEvent" />.</param>
public class ClusterConfigSyncSettingsRecorder(
    IClusterSyncedSettingsStateRepository stateRepository,
    IUnitOfWork unitOfWork,
    IOptionsMonitor<ClusterOptions> clusterOptions,
    IDnsServerEventPublisher eventPublisher
)
{
    /// <summary>
    ///     This method is the one way a synced settings controller saves a write: it checks the
    ///     catalogue, merges the file settings into the runtime configuration file, then records
    ///     and publishes the write (<see cref="RecordAndPublishAsync" />). The catalogue check
    ///     comes first so a refused write leaves the file untouched, and this node and its peers
    ///     never disagree about a key that only one of them has.
    /// </summary>
    /// <param name="sectionName">The section name; see <see cref="RecordAndPublishAsync" />.</param>
    /// <param name="settings">
    ///     The values as the operator entered them. They are catalogued and sent to peers.
    /// </param>
    /// <param name="fileSettings">
    ///     What is written to this node's file: <paramref name="settings" /> as they are, or with
    ///     secrets encrypted by <see cref="Ninlil.Web.Configuration.ConfigurationSecretSettings.ProtectForFile" />.
    /// </param>
    /// <param name="configurationFilePath">The runtime configuration file.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <exception cref="InvalidOperationException">
    ///     The section or a key is not in <see cref="ClusterSyncedSettingsCatalog" />. Nothing is
    ///     written.
    /// </exception>
    public async Task ApplyAndRecordAsync(
        string sectionName,
        IReadOnlyList<PresetConfigurationSetting> settings,
        IReadOnlyList<PresetConfigurationSetting> fileSettings,
        string configurationFilePath,
        CancellationToken stoppingToken
    )
    {
        ClusterSyncedSettingsCatalog.EnsureCatalogued(sectionName, settings);

        await PresetConfigurationFileApplier.ApplyAsync(fileSettings, configurationFilePath);

        await RecordAndPublishAsync(sectionName, settings, stoppingToken);
    }

    /// <summary>
    ///     This method records a settings write that has just been applied, with this node as its
    ///     origin, and publishes it to the cluster. Each value is sent as a
    ///     <see cref="JsonElement" /> (see <see cref="SettingsSyncEntry" />), so lists, numbers,
    ///     booleans and <see langword="null" /> keep their JSON types.
    /// </summary>
    /// <param name="sectionName">
    ///     The catalogue section name. This can be an options section (for example
    ///     <c>"DnsServer:Cookies"</c>) or an independently synced list such as
    ///     <see cref="ClusterSyncedSettingsCatalog.RaPrefixes" />. Peers receive it as
    ///     <see cref="ClusterConfigSyncEnvelope.EntityKey" /> and look up their state row by it, so
    ///     every node must use the same value.
    /// </param>
    /// <param name="settings">The configuration values that were just written.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <exception cref="InvalidOperationException">
    ///     The section, or a key of <paramref name="settings" />, is not in
    ///     <see cref="ClusterSyncedSettingsCatalog" />. Nothing is recorded or published.
    /// </exception>
    public async Task RecordAndPublishAsync(
        string sectionName,
        IReadOnlyList<PresetConfigurationSetting> settings,
        CancellationToken stoppingToken
    )
    {
        // A section or key outside the catalogue would sync live but never reach a node that
        // joins later, because a backfill sends only what the catalogue lists. Refusing it here
        // makes a new synced setting fail its own first test until it is catalogued.
        ClusterSyncedSettingsCatalog.EnsureCatalogued(sectionName, settings);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid ownNodeId = clusterOptions.CurrentValue.NodeId;

        ClusterSyncedSettingsStateEntity state = await stateRepository.FindBySectionNameAsync(
            sectionName,
            stoppingToken
        );

        if (state is null)
        {
            state = new ClusterSyncedSettingsStateEntity
            {
                Id = Guid.NewGuid(),
                SectionName = sectionName,
                CreatedAtUtc = now,
                OriginatingNodeId = ownNodeId,
            };
            await stateRepository.AddAsync(state, stoppingToken);
        }
        else
        {
            state.UpdatedAtUtc = now;
            state.OriginatingNodeId = ownNodeId;
            stateRepository.Update(state);
        }

        await unitOfWork.SaveChangesAsync(stoppingToken);

        string settingsJson = SettingsSyncEntry.ToPayloadJson(
            settings.Select(setting => new SettingsSyncEntry(
                setting.SectionPath,
                setting.Key,
                JsonSerializer.SerializeToElement(setting.Value)
            ))
        );

        eventPublisher.Publish(
            new ClusterConfigSettingsChangedEvent(now, sectionName, settingsJson)
        );
    }
}
