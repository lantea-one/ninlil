// Define our namespace.
namespace Ninlil.Dns.Server.Presets.Tests;

/// <summary>
///     This class checks the built-in presets in <see cref="DnsServerPresetCatalog" />: name
///     lookup, the layering of Baseline, Protective and Family, and the shape of their
///     filter-list subscriptions. It inspects the definitions only; nothing is applied.
/// </summary>
public class DnsServerPresetCatalogTests
{
    /// <summary>Checks the complete roster of built-in names exposed by the catalog.</summary>
    [Fact]
    public void All_ListsTheBuiltInPresetsInDisplayOrder()
    {
        Assert.Equal(
            [
                "Open",
                "Baseline",
                "Protective",
                "Family",
                "FIPS",
                "FirefoxCanary",
                "DisablePrivateRelay",
                "RestoreProbeResolution",
            ],
            DnsServerPresetCatalog.All.Select(preset => preset.Name)
        );
    }

    /// <summary>
    ///     Probe policies are explicit choices. No hardening tier changes either signal,
    ///     and the reset leaves all unrelated settings in place.
    /// </summary>
    [Fact]
    public void ProbePresets_ChangeOnlyTheRequestedPipelineFlags()
    {
        PresetConfigurationSetting firefox = new("DnsServer:Pipeline", "EnableFirefoxCanary", true);
        PresetConfigurationSetting relay = new("DnsServer:Pipeline", "DisablePrivateRelay", true);
        Assert.Equal([firefox], DnsServerPresetCatalog.FirefoxCanary.ConfigurationSettings);
        Assert.Equal([relay], DnsServerPresetCatalog.DisablePrivateRelay.ConfigurationSettings);
        Assert.Equal(
            [firefox with { Value = false }, relay with { Value = false }],
            DnsServerPresetCatalog.RestoreProbeResolution.ConfigurationSettings
        );
        foreach (PresetDefinition preset in DnsServerPresetCatalog.All)
        {
            if (
                preset == DnsServerPresetCatalog.FirefoxCanary
                || preset == DnsServerPresetCatalog.DisablePrivateRelay
                || preset == DnsServerPresetCatalog.RestoreProbeResolution
            )
                Assert.Empty(preset.FilterListSubscriptions);
            else
                Assert.DoesNotContain(
                    preset.ConfigurationSettings,
                    setting => setting.Key == firefox.Key || setting.Key == relay.Key
                );
        }
    }

    /// <summary>Resolves case variants to the same Family definition instance.</summary>
    [Theory]
    [InlineData("family")]
    [InlineData("FAMILY")]
    [InlineData("Family")]
    public void TryGetByNameIsCaseInsensitive(string name)
    {
        Assert.True(DnsServerPresetCatalog.TryGetByName(name, out PresetDefinition preset));
        Assert.Same(DnsServerPresetCatalog.Family, preset);
    }

    /// <summary>Returns no definition for a name that the catalog does not register.</summary>
    [Fact]
    public void TryGetByNameFailsForAnUnknownName()
    {
        Assert.False(
            DnsServerPresetCatalog.TryGetByName("Nonexistent", out PresetDefinition preset)
        );
        Assert.Null(preset);
    }

    /// <summary>Keeps every Baseline configuration setting in the Protective preset.</summary>
    [Fact]
    public void ProtectiveLayersOnTopOfEveryBaselineSetting()
    {
        foreach (
            PresetConfigurationSetting setting in DnsServerPresetCatalog
                .Baseline
                .ConfigurationSettings
        )
            Assert.Contains(setting, DnsServerPresetCatalog.Protective.ConfigurationSettings);
    }

    /// <summary>
    ///     Keeps the Protective options and subscription when Family adds its extra list.
    /// </summary>
    [Fact]
    public void FamilyLayersOnTopOfEveryProtectiveSettingAndSubscription()
    {
        foreach (
            PresetConfigurationSetting setting in DnsServerPresetCatalog
                .Protective
                .ConfigurationSettings
        )
            Assert.Contains(setting, DnsServerPresetCatalog.Family.ConfigurationSettings);

        foreach (
            PresetFilterListSubscription subscription in DnsServerPresetCatalog
                .Protective
                .FilterListSubscriptions
        )
            Assert.Contains(subscription, DnsServerPresetCatalog.Family.FilterListSubscriptions);
    }

    /// <summary>
    ///     Confines bundled filter subscriptions to the two presets that configure filtering lists.
    /// </summary>
    [Fact]
    public void OnlyProtectiveAndFamilyCarryFilterListSubscriptions()
    {
        Assert.Empty(DnsServerPresetCatalog.Open.FilterListSubscriptions);
        Assert.Empty(DnsServerPresetCatalog.Baseline.FilterListSubscriptions);
        Assert.NotEmpty(DnsServerPresetCatalog.Protective.FilterListSubscriptions);
        Assert.NotEmpty(DnsServerPresetCatalog.Family.FilterListSubscriptions);
        Assert.Empty(DnsServerPresetCatalog.Fips.FilterListSubscriptions);
    }

    /// <summary>
    ///     Checks that the Family description names the categories represented by its content list.
    /// </summary>
    [Fact]
    public void FamilyDescription_NamesTheThreeContentCategoriesItsListBlocks()
    {
        // The Family list is a hosts file of fake-news, gambling and adult domains, so the
        // description must not claim adult content alone.
        string description = DnsServerPresetCatalog.Family.Description;

        Assert.Contains("fake-news", description);
        Assert.Contains("gambling", description);
        Assert.Contains("adult", description);
    }

    /// <summary>Checks that Family adds subscriptions beyond the Protective set.</summary>
    [Fact]
    public void FamilyHasStrictlyMoreSubscriptionsThanProtective() =>
        Assert.True(
            DnsServerPresetCatalog.Family.FilterListSubscriptions.Count
                > DnsServerPresetCatalog.Protective.FilterListSubscriptions.Count
        );

    /// <summary>
    ///     Requires usable absolute URLs for subscriptions without relying on a base URL.
    /// </summary>
    [Fact]
    public void EverySubscriptionUrlIsAbsolute()
    {
        foreach (
            PresetFilterListSubscription subscription in DnsServerPresetCatalog.All.SelectMany(
                preset => preset.FilterListSubscriptions
            )
        )
            Assert.True(Uri.IsWellFormedUriString(subscription.SubscriptionUrl, UriKind.Absolute));
    }

    /// <summary>
    ///     Keeps subscription names distinct within a preset so each list has a unique identity.
    /// </summary>
    [Fact]
    public void EveryPresetsOwnSubscriptionListHasUniqueNames()
    {
        // Family reuses Protective's subscription (same name, same list), so names only need to
        // be unique within one preset, not across the catalog.
        foreach (PresetDefinition preset in DnsServerPresetCatalog.All)
        {
            List<string> names = [.. preset.FilterListSubscriptions.Select(s => s.Name)];
            Assert.Equal(names.Count, names.Distinct().Count());
        }
    }
}
