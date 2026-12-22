using System.Text.Json.Nodes;

// Define our namespace.
namespace Ninlil.Dns.Server.Presets.Tests;

/// <summary>
///     This class tests <see cref="PresetConfigurationFileApplier" /> by writing presets and
///     setting lists to a JSON file in a temporary directory and parsing the file back.
/// </summary>
public sealed class PresetConfigurationFileApplierTests : IDisposable
{
    private readonly string _tempDirectory = Directory
        .CreateTempSubdirectory("ninlil-preset-tests-")
        .FullName;

    private string ConfigPath => Path.Combine(_tempDirectory, "appsettings.json");

    /// <summary>Removes the temporary configuration directory allocated for this test.</summary>
    public void Dispose() => Directory.Delete(_tempDirectory, recursive: true);

    private async Task<JsonObject> ReadBackAsync() =>
        (JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(ConfigPath));

    /// <summary>Bootstraps a missing configuration file and writes the Baseline values.</summary>
    [Fact]
    public async Task ApplyingBaselineToANonExistentFileCreatesItWithTheRightValues()
    {
        Assert.False(File.Exists(ConfigPath));

        await PresetConfigurationFileApplier.ApplyAsync(
            DnsServerPresetCatalog.Baseline,
            ConfigPath
        );

        JsonObject root = await ReadBackAsync();

        Assert.True(root["DnsServer"]["RateLimiting"]["Enable"].GetValue<bool>());
        Assert.Equal(20, root["DnsServer"]["RateLimiting"]["QueriesPerSecond"].GetValue<int>());
        Assert.True(root["DnsServer"]["Cookies"]["Enable"].GetValue<bool>());
        Assert.False(root["DnsServer"]["Cookies"]["Require"].GetValue<bool>());
        Assert.False(root["DnsServer"]["Filtering"]["Enable"].GetValue<bool>());
    }

    /// <summary>
    ///     Preserves unrelated values inside the DNS configuration and under another application's
    ///     root.
    /// </summary>
    [Fact]
    public async Task ApplyingAPresetNeverTouchesAnUnrelatedPreExistingSetting()
    {
        await File.WriteAllTextAsync(
            ConfigPath,
            """
            { "DnsServer": { "Recursive": { "MaxReferralDepth": 42 } }, "SomeOtherApp": { "Value": "keep-me" } }
            """
        );

        await PresetConfigurationFileApplier.ApplyAsync(
            DnsServerPresetCatalog.Baseline,
            ConfigPath
        );

        JsonObject root = await ReadBackAsync();

        Assert.Equal(42, root["DnsServer"]["Recursive"]["MaxReferralDepth"].GetValue<int>());
        Assert.Equal("keep-me", root["SomeOtherApp"]["Value"].GetValue<string>());
        // Baseline's settings were applied as well.
        Assert.True(root["DnsServer"]["RateLimiting"]["Enable"].GetValue<bool>());
    }

    /// <summary>
    ///     Restores the Open settings for the algorithm restrictions after applying the FIPS
    ///     policy.
    /// </summary>
    [Fact]
    public async Task ApplyingOpenAfterFipsResetsEveryCryptoRestrictionKnob()
    {
        await PresetConfigurationFileApplier.ApplyAsync(DnsServerPresetCatalog.Fips, ConfigPath);
        JsonObject afterFips = await ReadBackAsync();
        Assert.True(afterFips["DnsServer"]["Dnssec"]["AllowedAlgorithms"].AsArray().Count > 0);
        Assert.Equal(
            "Tls12, Tls13",
            afterFips["DnsServer"]
                ["Protocol"]["DnsOverTls"]["Certificate"]["AllowedProtocols"]
                .GetValue<string>()
        );

        await PresetConfigurationFileApplier.ApplyAsync(DnsServerPresetCatalog.Open, ConfigPath);
        JsonObject afterOpen = await ReadBackAsync();

        Assert.Empty(afterOpen["DnsServer"]["Dnssec"]["AllowedAlgorithms"].AsArray());
        Assert.Equal(
            "None",
            afterOpen["DnsServer"]
                ["Protocol"]["DnsOverTls"]["Certificate"]["AllowedProtocols"]
                .GetValue<string>()
        );
        Assert.False(afterOpen["DnsServer"]["RateLimiting"]["Enable"].GetValue<bool>());
    }

    /// <summary>Checks the exact algorithm selection written by the FIPS preset.</summary>
    [Fact]
    public async Task ApplyingFipsWritesExactlyTheThreeConfirmedAlgorithmNames()
    {
        await PresetConfigurationFileApplier.ApplyAsync(DnsServerPresetCatalog.Fips, ConfigPath);
        JsonObject root = await ReadBackAsync();

        List<string> algorithms =
        [
            .. root["DnsServer"]
                ["Dnssec"]["AllowedAlgorithms"]
                .AsArray()
                .Select(node => node.GetValue<string>()),
        ];

        Assert.Equal(["RsaSha256", "EcdsaP256Sha256", "EcdsaP384Sha384"], algorithms);
    }

    /// <summary>
    ///     Keeps structured route items as JSON objects inside an array so options binding can read
    ///     them.
    /// </summary>
    [Fact]
    public async Task ApplyingASettingWhoseValueIsAListOfStructuredObjectsWritesARealJsonArrayOfObjects()
    {
        // A list of objects (such as Router Advertisement routes) must be written as an array of
        // JSON objects; JsonValue.Create would throw for these element types.
        await PresetConfigurationFileApplier.ApplyAsync(
            [
                new PresetConfigurationSetting(
                    "DhcpServer:Ra",
                    "Routes",
                    new[]
                    {
                        new
                        {
                            Prefix = "2001:db8:5::",
                            PrefixLength = 64,
                            Preference = "High",
                        },
                        new
                        {
                            Prefix = "2001:db8:6::",
                            PrefixLength = 48,
                            Preference = "Low",
                        },
                    }
                ),
            ],
            ConfigPath
        );

        JsonObject root = await ReadBackAsync();
        JsonArray routes = (JsonArray)root["DhcpServer"]["Ra"]["Routes"];

        Assert.Equal(2, routes.Count);
        Assert.Equal("2001:db8:5::", routes[0]["Prefix"].GetValue<string>());
        Assert.Equal(64, routes[0]["PrefixLength"].GetValue<int>());
        Assert.Equal("High", routes[0]["Preference"].GetValue<string>());
        Assert.Equal("2001:db8:6::", routes[1]["Prefix"].GetValue<string>());
        Assert.Equal(48, routes[1]["PrefixLength"].GetValue<int>());
        Assert.Equal("Low", routes[1]["Preference"].GetValue<string>());
    }

    /// <summary>Verifies a second application yields the same configuration text.</summary>
    [Fact]
    public async Task ReapplyingTheSamePresetTwiceProducesTheSameResult()
    {
        await PresetConfigurationFileApplier.ApplyAsync(DnsServerPresetCatalog.Family, ConfigPath);
        string firstApply = await File.ReadAllTextAsync(ConfigPath);

        await PresetConfigurationFileApplier.ApplyAsync(DnsServerPresetCatalog.Family, ConfigPath);
        string secondApply = await File.ReadAllTextAsync(ConfigPath);

        Assert.Equal(firstApply, secondApply);
    }

    /// <summary>
    ///     Exercises concurrent merges against one path and checks that all distinct keys survive.
    /// </summary>
    [Fact]
    public async Task ParallelAppliesWithDistinctKeysKeepEveryKey()
    {
        await Task.WhenAll(
            Enumerable
                .Range(0, 32)
                .Select(index =>
                    Task.Run(() =>
                        PresetConfigurationFileApplier.ApplyAsync(
                            [new PresetConfigurationSetting("Parallel", $"Key{index}", index)],
                            ConfigPath
                        )
                    )
                )
        );

        JsonObject root = await ReadBackAsync();

        for (int index = 0; index < 32; index++)
            Assert.Equal(index, root["Parallel"][$"Key{index}"].GetValue<int>());
    }

    /// <summary>
    ///     Reads permissive JSON and preserves its existing values while adding the preset
    ///     settings.
    /// </summary>
    [Fact]
    public async Task AFileWithCommentsAndTrailingCommasIsMerged()
    {
        await File.WriteAllTextAsync(
            ConfigPath,
            """
            {
                // A comment the rewrite drops.
                "Existing": { "Kept": "yes", },
            }
            """
        );

        await PresetConfigurationFileApplier.ApplyAsync(
            [new PresetConfigurationSetting("Added", "Key", "value")],
            ConfigPath
        );

        JsonObject root = await ReadBackAsync();

        Assert.Equal("yes", root["Existing"]["Kept"].GetValue<string>());
        Assert.Equal("value", root["Added"]["Key"].GetValue<string>());
    }

    /// <summary>Keeps the owner-only Unix mode through an atomic update.</summary>
    [Fact]
    public async Task AnOwnerOnlyFileStaysOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
            return;

        await File.WriteAllTextAsync(ConfigPath, "{}");
        UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(ConfigPath, mode);

        await PresetConfigurationFileApplier.ApplyAsync(
            [new PresetConfigurationSetting("Section", "Key", "value")],
            ConfigPath
        );

        Assert.Equal(mode, File.GetUnixFileMode(ConfigPath));
    }

    /// <summary>Refuses a non-object root and preserves the original bytes.</summary>
    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{ this is not json")]
    public async Task AFileThatIsNotAJsonObjectIsRefusedAndLeftUnchanged(string content)
    {
        await File.WriteAllTextAsync(ConfigPath, content);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PresetConfigurationFileApplier.ApplyAsync(
                [new PresetConfigurationSetting("Section", "Key", "value")],
                ConfigPath
            )
        );

        Assert.Equal(content, await File.ReadAllTextAsync(ConfigPath));
    }
}
