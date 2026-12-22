using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dhcp.Common.Wire.Ra;
using Ninlil.Dhcp.Protocol.Ra;
using Ninlil.Dhcp.Server.Ra;
using Ninlil.Dhcp.Server.Ra.Extension;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Web.ClusterSync;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Exercises RA prefix settings over HTTP on an isolated, reloading runtime configuration.</summary>
[Collection(WebTestCollection.Name)]
public sealed class RaPrefixSettingsTests(NinlilDnsWebApplicationFactory factory)
{
    private const string Endpoint = "/api/dhcp-settings/ra";

    /// <summary>Shorter runtime arrays replace every earlier index, including interface-specific values.</summary>
    [Theory]
    [InlineData("[]", 0)]
    [InlineData("""[{"Prefix":"2001:db8:3::"}]""", 1)]
    public void BindRa_WithShorterRuntimeLists_DropsSupersededEntries(string prefixes, int count)
    {
        const string defaults = """
            {"DhcpServer":{"Ra":{
                "Prefixes":[{"Prefix":"2001:db8:1::"},{"Prefix":"2001:db8:2::"}],
                "InterfaceOverrides":[
                    {"InterfaceName":"a","Prefixes":[{"Prefix":"2001:db8:1::"}]},
                    {"InterfaceName":"b","Prefixes":[{"Prefix":"2001:db8:2::"}]},
                    {"InterfaceName":"c"}
                ]
            }}}
            """;
        string runtime = $$$$"""
            {"DhcpServer":{"Ra":{
                "Prefixes":{{{{prefixes}}}},
                "InterfaceOverrides":[{"InterfaceName":"a","Prefixes":[]},{"InterfaceName":"b"}]
            }}}
            """;
        using var configuration = new ConfigurationManager();
        ((IConfigurationBuilder)configuration)
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(defaults)))
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(runtime)));
        var services = new ServiceCollection();
        services.AddNinlilDhcpServerRa(configuration);
        using ServiceProvider container = services.BuildServiceProvider();
        RaOptions live = container.GetRequiredService<IOptions<RaOptions>>().Value;
        Assert.Equal(count, live.Prefixes.Count);
        if (count > 0)
            Assert.Equal("2001:db8:3::", Assert.Single(live.Prefixes).Prefix);
        Assert.Collection(
            live.InterfaceOverrides,
            entry => Assert.Empty(entry.Prefixes),
            entry => Assert.Null(entry.Prefixes)
        );
    }

    /// <summary>A patch updates both the API representation and the next built advertisement.</summary>
    [Fact]
    public async Task PatchRa_WithSharedPrefix_ReloadsTheNextAdvertisement()
    {
        using TestHost host = new(factory);
        using HttpClient client = await host.CreateClientAsync();
        var provider = host.Factory.Services.GetRequiredService<IRaAdvertisementProvider>();
        Assert.DoesNotContain(
            AdvertisedPrefixes(provider),
            option => option.Prefix.Equals(IPAddress.Parse("2001:db8:1::"))
        );

        using HttpResponseMessage response = await client.PatchAsJsonAsync(
            Endpoint,
            new
            {
                prefixes = new[]
                {
                    new
                    {
                        prefix = "2001:db8:1::",
                        prefixLength = 64,
                        autonomous = true,
                        onLink = false,
                        validLifetime = "00:30:00",
                        preferredLifetime = "00:15:00",
                    },
                },
            }
        );
        response.EnsureSuccessStatusCode();
        Assert.Equal(
            RuntimeSettingsWriteResult.HotReloadedNote,
            (await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>()).Note
        );

        using JsonDocument saved = JsonDocument.Parse(await File.ReadAllTextAsync(host.Path));
        var settings = saved.RootElement.GetProperty("DhcpServer").GetProperty("Ra");
        Assert.True(
            settings.TryGetProperty("Prefixes", out _),
            "PATCH should persist the shared prefix list."
        );

        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        while (!AdvertisedPrefixes(provider).Any())
            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);

        var advertised = Assert.Single(AdvertisedPrefixes(provider));
        Assert.Equal(IPAddress.Parse("2001:db8:1::"), advertised.Prefix);
        Assert.Equal(64, advertised.PrefixLength);
        Assert.True(advertised.Autonomous);
        Assert.False(advertised.OnLink);
        Assert.Equal(TimeSpan.FromMinutes(30), advertised.ValidLifetime);
        Assert.Equal(TimeSpan.FromMinutes(15), advertised.PreferredLifetime);

        JsonElement detail = await client.GetFromJsonAsync<JsonElement>(Endpoint);
        JsonElement prefix = Assert.Single(detail.GetProperty("prefixes").EnumerateArray());
        Assert.Equal("2001:db8:1::", prefix.GetProperty("prefix").GetString());
        Assert.Equal(64, prefix.GetProperty("prefixLength").GetInt32());
        Assert.True(prefix.GetProperty("autonomous").GetBoolean());
        Assert.False(prefix.GetProperty("onLink").GetBoolean());
        Assert.Equal("00:30:00", prefix.GetProperty("validLifetime").GetString());
        Assert.Equal("00:15:00", prefix.GetProperty("preferredLifetime").GetString());
    }

    private static IReadOnlyList<RaPrefixInformationOption> AdvertisedPrefixes(
        IRaAdvertisementProvider provider,
        string interfaceName = null
    )
    {
        var advertisement = provider.BuildCurrentAdvertisement(interfaceName);
        return
            advertisement is not null
            && advertisement.TryGetPrefixInformationOptions(out var prefixes)
            ? prefixes
            : [];
    }

    /// <summary>Bad prefix data is rejected with the full field path in the response.</summary>
    [Theory]
    [InlineData("""[{"prefix":"192.0.2.1"}]""", "prefixes[0].prefix")]
    [InlineData("""[{"prefix":"2001:db8:1::1"}]""", "prefixes[0].prefix")]
    [InlineData("""[{"prefix":"[2001:db8::]:53"}]""", "prefixes[0].prefix")]
    [InlineData("""[{"prefix":"fe80::"}]""", "prefixes[0].prefix")]
    [InlineData("""[{"prefix":"ff00::"}]""", "prefixes[0].prefix")]
    [InlineData("""[{"prefix":"2001:db8::","prefixLength":129}]""", "prefixes[0].prefixLength")]
    [InlineData(
        """[{"prefix":"2001:db8:1::","prefixLength":48,"autonomous":true}]""",
        "prefixes[0].prefixLength"
    )]
    [InlineData(
        """[{"prefix":"2001:db8:1::","validLifetime":"00:10:00","preferredLifetime":"00:11:00"}]""",
        "prefixes[0].preferredLifetime"
    )]
    [InlineData(
        """[{"prefix":"2001:db8:1::"},{"prefix":"2001:0db8:0001:0::"}]""",
        "prefixes[1].prefix"
    )]
    public async Task PatchRa_WithInvalidPrefix_ReturnsFieldError(
        string prefixes,
        string expectedField
    )
    {
        using HttpClient client = await CreateAuthenticatedClientAsync(factory.CreateClient());
        using JsonDocument body = JsonDocument.Parse(prefixes);
        using HttpResponseMessage response = await client.PatchAsJsonAsync(
            Endpoint,
            new { prefixes = body.RootElement }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(expectedField, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Invalid override prefixes report both array indices.</summary>
    [Fact]
    public async Task PatchRa_WithInvalidOverridePrefix_ReturnsNestedFieldError()
    {
        using TestHost host = new(factory);
        using HttpClient client = await host.CreateClientAsync();
        using JsonDocument body = JsonDocument.Parse(
            """
            {"interfaceOverrides":[{"interfaceName":"test-local","prefixes":[{"prefix":"fe80::"}]}]}
            """
        );
        using HttpResponseMessage response = await client.PatchAsJsonAsync(
            Endpoint,
            body.RootElement
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(
            "interfaceOverrides[0].prefixes[0].prefix",
            await response.Content.ReadAsStringAsync()
        );
    }

    /// <summary>A no-op does not replace the file or advance the cluster clock, even with implicit defaults.</summary>
    [Fact]
    public async Task PatchRa_WithEquivalentSharedPrefixes_LeavesTheListUntouched()
    {
        const string initial = """
            {"DhcpServer":{"Ra":{"Prefixes":[{"Prefix":"2001:0db8:1::"}]}}}
            """;
        using TestHost host = new(factory, initial);
        using HttpClient client = await host.CreateClientAsync();
        using HttpResponseMessage saved = await client.PatchAsJsonAsync(
            Endpoint,
            new { prefixes = new[] { new { prefix = "2001:db8:1::" } } }
        );
        saved.EnsureSuccessStatusCode();
        Assert.Empty(host.Publisher.Events);
        Assert.Equal(initial, await File.ReadAllTextAsync(host.Path));
    }

    /// <summary>An operator can read and repair lists with null entries in the runtime file.</summary>
    [Fact]
    public async Task GetRa_WithNullPrefixEntries_ShowsTheRemainingPrefixes()
    {
        using TestHost host = new(
            factory,
            """
            {"DhcpServer":{"Ra":{
                "Prefixes":[null,{"Prefix":"2001:db8:1::"}],
                "InterfaceOverrides":[{"InterfaceName":"test-lan","Prefixes":[null,{"Prefix":"2001:db8:2::"}]}]
            }}}
            """
        );
        using HttpClient client = await host.CreateClientAsync();
        JsonElement detail = await client.GetFromJsonAsync<JsonElement>(Endpoint);
        Assert.Equal(
            "2001:db8:1::",
            Assert
                .Single(detail.GetProperty("prefixes").EnumerateArray())
                .GetProperty("prefix")
                .GetString()
        );
        var local = Assert.Single(detail.GetProperty("interfaceOverrides").EnumerateArray());
        Assert.Equal(
            "2001:db8:2::",
            Assert
                .Single(local.GetProperty("prefixes").EnumerateArray())
                .GetProperty("prefix")
                .GetString()
        );
    }

    /// <summary>The recorder sends one shared prefix leaf while interfaces stay node-local.</summary>
    [Fact]
    public async Task PatchRa_WithOverridePrefixes_AdvertisesOverridesWithoutPublishingThem()
    {
        // The API can edit the prefix list without erasing the interface's file-only routes.
        using TestHost host = new(
            factory,
            """
            {"DhcpServer":{"Ra":{"InterfaceOverrides":[
                {"InterfaceName":"test-lan","Routes":[{"Prefix":"2001:db8:9::","PrefixLength":48}]}
            ]}}}
            """
        );
        using HttpClient client = await host.CreateClientAsync();
        var provider = host.Factory.Services.GetRequiredService<IRaAdvertisementProvider>();
        const string patch = """
            {
                "prefixes":[{"prefix":"2001:db8:1::"}],
                "interfaceOverrides":[
                    {"interfaceName":"test-lan","prefixes":[{"prefix":"2001:db8:2::","onLink":false}]},
                    {"interfaceName":"test-empty","prefixes":[]},
                    {"interfaceName":"test-inherit","prefixes":null}
                ]
            }
            """;
        using JsonDocument update = JsonDocument.Parse(patch);
        using HttpResponseMessage saved = await client.PatchAsJsonAsync(
            Endpoint,
            update.RootElement
        );
        saved.EnsureSuccessStatusCode();

        var published = Assert.Single(host.Publisher.Events);
        Assert.Equal("DhcpServer:Ra:Prefixes", published.SectionName);
        var entry = Assert.Single(
            JsonSerializer.Deserialize<List<SettingsSyncEntry>>(published.SettingsJson)
        );
        Assert.Equal("DhcpServer:Ra", entry.SectionPath);
        Assert.Equal("Prefixes", entry.Key);
        Assert.Single(entry.Value.EnumerateArray());
        Assert.DoesNotContain("2001:db8:2::", published.SettingsJson);

        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        IPAddress local = IPAddress.Parse("2001:db8:2::");
        while (!AdvertisedPrefixes(provider, "test-lan").Any(option => option.Prefix.Equals(local)))
            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);

        JsonElement detail = await client.GetFromJsonAsync<JsonElement>(Endpoint);
        JsonElement[] overrides = detail
            .GetProperty("interfaceOverrides")
            .EnumerateArray()
            .ToArray();
        JsonElement localPrefix = Assert.Single(
            overrides[0].GetProperty("prefixes").EnumerateArray()
        );
        Assert.Equal(local.ToString(), localPrefix.GetProperty("prefix").GetString());
        Assert.False(localPrefix.GetProperty("onLink").GetBoolean());
        Assert.True(
            provider
                .BuildCurrentAdvertisement("test-lan")
                .TryGetRouteInformationOptions(out var routes)
        );
        Assert.Equal(IPAddress.Parse("2001:db8:9::"), Assert.Single(routes).Prefix);
        Assert.Empty(overrides[1].GetProperty("prefixes").EnumerateArray());
        if (overrides[2].TryGetProperty("prefixes", out JsonElement inherited))
            Assert.Equal(JsonValueKind.Null, inherited.ValueKind);
        Assert.Empty(AdvertisedPrefixes(provider, "test-empty"));
        Assert.Equal(
            IPAddress.Parse("2001:db8:1::"),
            Assert.Single(AdvertisedPrefixes(provider, "test-inherit")).Prefix
        );

        using JsonDocument localOnly = JsonDocument.Parse(
            """
            {"interfaceOverrides":[{"interfaceName":"test-lan","prefixes":[{"prefix":"2001:db8:3::"}]}]}
            """
        );
        using HttpResponseMessage changedOverride = await client.PatchAsJsonAsync(
            Endpoint,
            localOnly.RootElement
        );
        changedOverride.EnsureSuccessStatusCode();
        using HttpResponseMessage sameShared = await client.PatchAsJsonAsync(
            Endpoint,
            new { prefixes = new[] { new { prefix = "2001:db8:1::" } } }
        );
        sameShared.EnsureSuccessStatusCode();
        Assert.Single(host.Publisher.Events);

        using HttpResponseMessage cleared = await client.PatchAsJsonAsync(
            Endpoint,
            new { prefixes = Array.Empty<object>() }
        );
        cleared.EnsureSuccessStatusCode();
        Assert.Equal(2, host.Publisher.Events.Count);
        // A polling file watcher can take a full interval to observe each separate write.
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        while (AdvertisedPrefixes(provider).Any())
            await Task.Delay(TimeSpan.FromMilliseconds(50), deadline.Token);
        JsonElement clearedDetail = await client.GetFromJsonAsync<JsonElement>(Endpoint);
        Assert.Empty(clearedDetail.GetProperty("prefixes").EnumerateArray());
    }

    private static async Task<HttpClient> CreateAuthenticatedClientAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );
        response.EnsureSuccessStatusCode();
        LoginResponse login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );
        return client;
    }

    /// <summary>Captures settings events emitted by the recorder during API writes.</summary>
    private sealed class CapturingPublisher : IDnsServerEventPublisher
    {
        /// <summary>Settings events captured during the test's sequential requests.</summary>
        public List<ClusterConfigSettingsChangedEvent> Events { get; } = [];

        /// <inheritdoc />
        public void Publish(IDnsServerEvent domainEvent)
        {
            if (domainEvent is ClusterConfigSettingsChangedEvent settings)
                Events.Add(settings);
        }
    }

    /// <summary>Provides a test server that writes and reloads a dedicated JSON file.</summary>
    private sealed class TestHost : IDisposable
    {
        private readonly string directory = Directory
            .CreateTempSubdirectory("ninlil-ra-prefix-web-")
            .FullName;

        /// <summary>Starts a host with optional seed settings for testing updates to existing configuration.</summary>
        public TestHost(NinlilDnsWebApplicationFactory factory, string initialSettings = "{}")
        {
            Path = System.IO.Path.Combine(directory, "settings.json");
            File.WriteAllText(Path, initialSettings);
            // Set the file before Program resolves its configuration sources and the writer path.
            const string fileVariable =
                "NINLIL_DNS_SERVER_RUNTIME_SETTINGS_CONFIGURATION_FILE_PATH";
            string previous = Environment.GetEnvironmentVariable(fileVariable);
            try
            {
                Environment.SetEnvironmentVariable(fileVariable, Path);
                Factory = factory.CreateSecondHost(builder =>
                    builder.ConfigureTestServices(services =>
                        services.AddSingleton<IDnsServerEventPublisher>(Publisher)
                    )
                );
            }
            catch
            {
                TemporaryFiles.DeleteDirectory(directory);
                throw;
            }
            finally
            {
                Environment.SetEnvironmentVariable(fileVariable, previous);
            }
        }

        /// <summary>The isolated runtime configuration file used by the controller.</summary>
        public string Path { get; }

        /// <summary>The host that serves the settings API and builds advertisements.</summary>
        public WebApplicationFactory<Program> Factory { get; }

        /// <summary>Captures events after the recorder saves settings sync state.</summary>
        public CapturingPublisher Publisher { get; } = new();

        /// <summary>Signs in to the settings API as the bootstrap administrator.</summary>
        public Task<HttpClient> CreateClientAsync() =>
            CreateAuthenticatedClientAsync(Factory.CreateClient());

        /// <inheritdoc />
        public void Dispose()
        {
            Factory.Dispose();
            TemporaryFiles.DeleteDirectory(directory);
        }
    }
}
