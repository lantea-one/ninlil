using Ninlil.Dns.Server.Filtering.BlockedServices;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering.Tests;

/// <summary>
///     This class checks the shape of the static <see cref="BlockedServiceCatalog" /> data: unique
///     keys (so <c>BlockedServicesController</c> lookups are unambiguous), filled-in names and
///     descriptions, <c>https://</c> subscription URLs, and case-insensitive
///     <see cref="BlockedServiceCatalog.FindByKey" />.
/// </summary>
public class BlockedServiceCatalogTests
{
    /// <summary>
    ///     Requires entries so the blocked-service catalog can offer subscriptions.
    /// </summary>
    [Fact]
    public void Entries_IsNeverEmpty()
    {
        Assert.NotEmpty(BlockedServiceCatalog.Entries);
    }

    /// <summary>
    ///     Keeps case-insensitive lookup unambiguous by requiring distinct catalog keys.
    /// </summary>
    [Fact]
    public void Entries_EveryKeyIsUnique()
    {
        List<string> keys = [.. BlockedServiceCatalog.Entries.Select(entry => entry.Key)];

        Assert.Equal(keys.Distinct(StringComparer.OrdinalIgnoreCase).Count(), keys.Count);
    }

    /// <summary>
    ///     Requires a display label, description, and HTTPS subscription address for each catalog
    ///     entry.
    /// </summary>
    [Theory]
    [MemberData(nameof(EntryKeys))]
    public void Entries_EveryEntryHasARealHttpsSubscriptionUrl(string key)
    {
        BlockedServiceCatalogEntry entry = BlockedServiceCatalog.FindByKey(key);

        Assert.NotNull(entry);
        Assert.False(string.IsNullOrWhiteSpace(entry.DisplayName));
        Assert.False(string.IsNullOrWhiteSpace(entry.Description));
        Assert.StartsWith("https://", entry.SubscriptionUrl);
    }

    /// <summary>
    ///     Finds the canonical TikTok entry without depending on the caller's key casing.
    /// </summary>
    [Fact]
    public void FindByKey_IsCaseInsensitive()
    {
        BlockedServiceCatalogEntry entry = BlockedServiceCatalog.FindByKey("TikTok");

        Assert.NotNull(entry);
        Assert.Equal("tiktok", entry.Key);
    }

    /// <summary>
    ///     Reports an unknown service key without substituting another catalog entry.
    /// </summary>
    [Fact]
    public void FindByKey_WithAnUnknownKey_ReturnsNull()
    {
        Assert.Null(BlockedServiceCatalog.FindByKey("not-a-real-service"));
    }

    /// <summary>
    ///     Collects the keys that the uniqueness assertion compares case-insensitively.
    /// </summary>
    public static IEnumerable<object[]> EntryKeys() =>
        BlockedServiceCatalog.Entries.Select(entry => new object[] { entry.Key });
}
