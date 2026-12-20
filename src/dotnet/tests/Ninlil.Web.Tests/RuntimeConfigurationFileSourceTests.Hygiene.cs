using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration.Memory;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Covers hygiene settings with an isolated, reloadable file and the hosted-zone cache.</summary>
public partial class RuntimeConfigurationFileSourceTests
{
    private const string HygienePath = "/api/hygiene-settings";

    /// <summary>Single-field updates leave neighboring settings intact, and an empty list clears exemptions.</summary>
    [Fact]
    public async Task Hygiene_Patch_ReplacesOnlySuppliedSettingsAndReloads()
    {
        using TempSettingsFile file = new();
        using EnvironmentScope scope = new((FilePathVariable, file.Path));
        using WebApplicationFactory<Program> host = factory.CreateSecondHost(_ => { });
        using HttpClient client = await SignInAsAdminAsync(host);

        using HttpResponseMessage saved = await client.PatchAsJsonAsync(
            HygienePath,
            new
            {
                rebindProtection = true,
                rebindProtectionExemptDomains = new[] { "Trusted.Example." },
            }
        );
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        JsonElement changed = await WaitForHygieneAsync(
            client,
            settings => settings.GetProperty("rebindProtection").GetBoolean()
        );
        Assert.Equal(
            "trusted.example",
            Assert
                .Single(changed.GetProperty("rebindProtectionExemptDomains").EnumerateArray())
                .GetString()
        );
        Assert.True(changed.GetProperty("answerPrivateReverseLocally").GetBoolean());
        Assert.True(changed.GetProperty("keepSingleLabelNamesLocal").GetBoolean());

        using HttpResponseMessage cleared = await client.PatchAsJsonAsync(
            HygienePath,
            new { rebindProtectionExemptDomains = Array.Empty<string>() }
        );
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        JsonElement afterClear = await WaitForHygieneAsync(
            client,
            settings => settings.GetProperty("rebindProtectionExemptDomains").GetArrayLength() == 0
        );
        Assert.True(afterClear.GetProperty("rebindProtection").GetBoolean());
    }

    /// <summary>A runtime list replaces all lower-priority exemptions, even when it is empty.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Hygiene_PatchShorterExemptList_ReplacesLowerPriorityList(
        int replacementLength
    )
    {
        using TempSettingsFile file = new();
        using EnvironmentScope scope = new((FilePathVariable, file.Path));
        const string listPath = "DnsServer:Hygiene:RebindProtectionExemptDomains";
        using WebApplicationFactory<Program> host = factory.CreateSecondHost(builder =>
            builder.ConfigureAppConfiguration(
                (_, configuration) =>
                    configuration.Sources.Insert(
                        0,
                        new MemoryConfigurationSource
                        {
                            InitialData = new Dictionary<string, string>
                            {
                                [$"{listPath}:0"] = "first.example",
                                [$"{listPath}:1"] = "second.example",
                            },
                        }
                    )
            )
        );
        using HttpClient client = await SignInAsAdminAsync(host);
        JsonElement before = await WaitForHygieneAsync(client, _ => true);
        Assert.Equal(2, before.GetProperty("rebindProtectionExemptDomains").GetArrayLength());

        string[] replacement = replacementLength == 0 ? [] : ["replacement.example"];
        using HttpResponseMessage saved = await client.PatchAsJsonAsync(
            HygienePath,
            new { rebindProtection = true, rebindProtectionExemptDomains = replacement }
        );
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        // Observe a scalar updated by the same file write before checking the effective list.
        JsonElement after = await WaitForHygieneAsync(
            client,
            settings => settings.GetProperty("rebindProtection").GetBoolean()
        );
        Assert.Equal(
            replacement,
            after.GetProperty("rebindProtectionExemptDomains").Deserialize<string[]>()
        );
    }

    /// <summary>The status follows the authoritative zone cache and clears when the domain is disabled.</summary>
    [Fact]
    public async Task Hygiene_ConfigureLocalDomain_ShowsWhenZoneBecomesHosted()
    {
        using TempSettingsFile file = new();
        using EnvironmentScope scope = new((FilePathVariable, file.Path));
        using WebApplicationFactory<Program> host = factory.CreateSecondHost(_ => { });
        using HttpClient client = await SignInAsAdminAsync(host);
        string domain = $"lan-{Guid.NewGuid():N}";

        using HttpResponseMessage saved = await client.PatchAsJsonAsync(
            HygienePath,
            new { localDomain = domain }
        );
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        JsonElement configured = await WaitForHygieneAsync(
            client,
            settings => settings.GetProperty("localDomain").GetString() == domain
        );
        Assert.False(configured.GetProperty("localDomainZoneFound").GetBoolean());

        using HttpResponseMessage zone = await client.PostAsJsonAsync(
            "/api/zones",
            new { name = domain, type = "Primary" }
        );
        Assert.Equal(HttpStatusCode.Created, zone.StatusCode);
        await WaitForHygieneAsync(
            client,
            settings => settings.GetProperty("localDomainZoneFound").GetBoolean()
        );

        using HttpResponseMessage disabled = await client.PatchAsJsonAsync(
            HygienePath,
            new { localDomain = "" }
        );
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        JsonElement afterDisable = await WaitForHygieneAsync(
            client,
            settings => settings.GetProperty("localDomain").GetString() == ""
        );
        Assert.False(afterDisable.GetProperty("localDomainZoneFound").GetBoolean());
    }

    /// <summary>Invalid fields fail before any field from the patch is persisted.</summary>
    [Theory]
    [InlineData("""{"rebindProtection":true,"localDomain":"lan..example"}""")]
    [InlineData("""{"localDomain":"bad label"}""")]
    [InlineData("""{"localDomain":"."}""")]
    [InlineData("""{"rebindProtectionExemptDomains":["*.example"]}""")]
    [InlineData("""{"rebindProtectionExemptDomains":[""]}""")]
    public async Task Hygiene_PatchInvalidDomain_ReturnsBadRequestWithoutSaving(string patch)
    {
        using TempSettingsFile file = new();
        using EnvironmentScope scope = new((FilePathVariable, file.Path));
        using WebApplicationFactory<Program> host = factory.CreateSecondHost(_ => { });
        using HttpClient client = await SignInAsAdminAsync(host);
        using StringContent content = new(patch, Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await client.PatchAsync(HygienePath, content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(File.Exists(file.Path));
    }

    /// <summary>A caller with hygiene read access still needs the separate write permission.</summary>
    [Fact]
    public async Task Hygiene_PatchWithoutWritePermission_ReturnsForbidden()
    {
        using HttpClient admin = await SignInAsAdminAsync(factory);
        string name = $"hygiene-reader-{Guid.NewGuid():N}";
        const string password = "Hygiene-Reader-Password-1234!";
        using HttpResponseMessage created = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(name, password, $"{name}@localhost.local", "Hygiene reader")
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Guid userId = (await created.Content.ReadFromJsonAsync<UserSummary>()).Id;
        using HttpResponseMessage granted = await admin.PostAsJsonAsync(
            $"/api/users/{userId}/permissions",
            new UserPermissionRequest("hygienesettings:read")
        );
        Assert.Equal(HttpStatusCode.NoContent, granted.StatusCode);

        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage login = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(name, password)
        );
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        LoginResponse body = await login.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            body.AccessToken
        );

        using HttpResponseMessage read = await client.GetAsync(HygienePath);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using HttpResponseMessage denied = await client.PatchAsJsonAsync(
            HygienePath,
            new { rebindProtection = true }
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    private static async Task<JsonElement> WaitForHygieneAsync(
        HttpClient client,
        Func<JsonElement, bool> condition
    )
    {
        // Both the settings file watcher and the zone cache deliver updates asynchronously.
        JsonElement detail = default;
        for (int attempt = 0; attempt < 200; attempt++)
        {
            using HttpResponseMessage response = await client.GetAsync(HygienePath);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            detail = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (condition(detail))
                return detail;

            await Task.Delay(50);
        }

        Assert.Fail($"Hygiene settings did not reach the expected state. Last response: {detail}");
        return detail;
    }
}
