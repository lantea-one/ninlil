using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ninlil.Web.Controllers;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers <see cref="FilteringSettingsController" /> (whether the filter engine
///     runs and how it answers blocked queries) over HTTP on the shared in-process host, signed in
///     as an administrator or a user without permissions. It checks the compiled-in defaults, patches checked by reading the
///     host's temporary settings file
///     (<see cref="NinlilDnsWebApplicationFactory.RuntimeConfigurationFilePath" />) and the
///     returned note, and input validation.
/// </summary>
[Collection(WebTestCollection.Name)]
public class FilteringSettingsControllerTests(NinlilDnsWebApplicationFactory factory)
{
    private async Task<HttpClient> CreateAuthenticatedClientAsync(
        string userName = NinlilDnsWebApplicationFactory.AdminUserName,
        string password = NinlilDnsWebApplicationFactory.AdminPassword
    )
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(userName, password)
        );
        loginResponse.EnsureSuccessStatusCode();

        LoginResponse login = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );

        return client;
    }

    private static HttpRequestMessage PatchRequest(string url, object body) =>
        new(HttpMethod.Patch, url)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(body),
                Encoding.UTF8,
                "application/json"
            ),
        };

    /// <summary>
    ///     An unconfigured host reports the compiled filter behavior and the default IPv4 and IPv6
    ///     sinkhole values.
    /// </summary>
    [Fact]
    public async Task Get_ReturnsTheCompiledInDefaultsWhenNothingHasBeenConfigured()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/api/filtering-settings");
        response.EnsureSuccessStatusCode();

        FilteringSettingsDetail detail =
            await response.Content.ReadFromJsonAsync<FilteringSettingsDetail>();

        // Off by default, like the other feature switches (see DnsFilterOptions.Enable).
        Assert.False(detail.Enable);
        Assert.Empty(detail.BlockedQueryTypes);
        Assert.Equal("0.0.0.0", detail.SinkholeAddressV4);
        Assert.Equal("::", detail.SinkholeAddressV6);
        Assert.Equal(60u, detail.SinkholeTimeToLiveSeconds);

        // CNAME-cloaking protection is on by default, since it only applies once filtering is
        // on (see DnsFilterOptions.BlockCnameCloaking).
        Assert.True(detail.BlockCnameCloaking);
    }

    /// <summary>
    ///     The CNAME cloaking flag persists in the runtime filtering section and is reported as
    ///     hot-reloaded.
    /// </summary>
    [Fact]
    public async Task Patch_BlockCnameCloaking_IsWrittenToTheConfigurationFile()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        try
        {
            HttpResponseMessage response = await client.SendAsync(
                PatchRequest("/api/filtering-settings", new { blockCnameCloaking = false })
            );
            response.EnsureSuccessStatusCode();

            RuntimeSettingsWriteResult result =
                await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
            Assert.Equal(RuntimeSettingsWriteResult.HotReloadedNote, result.Note);

            JsonObject root = (JsonObject)
                JsonNode.Parse(await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath));
            Assert.False(root["DnsServer"]["Filtering"]["BlockCnameCloaking"].GetValue<bool>());
        }
        finally
        {
            // Write the default back to the shared settings file.
            await client.SendAsync(
                PatchRequest("/api/filtering-settings", new { blockCnameCloaking = true })
            );
        }
    }

    /// <summary>
    ///     Scalar filtering changes are written to their settings section and take effect without
    ///     a restart.
    /// </summary>
    [Fact]
    public async Task Patch_WithNewScalarValues_WritesThemToTheConfigurationFileAndReportsHotReload()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        try
        {
            HttpResponseMessage response = await client.SendAsync(
                PatchRequest(
                    "/api/filtering-settings",
                    new
                    {
                        enable = true,
                        blockResponseMode = "SinkholeAddress",
                        sinkholeAddressV4 = "203.0.113.1",
                        sinkholeAddressV6 = "2001:db8::1",
                        sinkholeTimeToLiveSeconds = 120,
                        precedence = "BlockWins",
                    }
                )
            );
            response.EnsureSuccessStatusCode();

            RuntimeSettingsWriteResult result =
                await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
            Assert.Equal(RuntimeSettingsWriteResult.HotReloadedNote, result.Note);

            JsonObject root = (JsonObject)
                JsonNode.Parse(await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath));
            JsonObject section = (JsonObject)root["DnsServer"]["Filtering"];
            Assert.True(section["Enable"].GetValue<bool>());
            Assert.Equal("SinkholeAddress", section["BlockResponseMode"].GetValue<string>());
            Assert.Equal("203.0.113.1", section["SinkholeAddressV4"].GetValue<string>());
            Assert.Equal("2001:db8::1", section["SinkholeAddressV6"].GetValue<string>());
            Assert.Equal(120u, section["SinkholeTimeToLiveSeconds"].GetValue<uint>());
            Assert.Equal("BlockWins", section["Precedence"].GetValue<string>());
        }
        finally
        {
            // Turn filtering off again in the shared settings file. The other fields written
            // above are left in the file.
            await client.SendAsync(PatchRequest("/api/filtering-settings", new { enable = false }));
        }
    }

    /// <summary>Both negative-data and refusal modes persist through the settings API.</summary>
    [Theory]
    [InlineData("NoData")]
    [InlineData("Refused")]
    public async Task Patch_BlockResponseMode_WritesTheChosenMode(string mode)
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        const string url = "/api/filtering-settings";
        FilteringSettingsDetail original = await client.GetFromJsonAsync<FilteringSettingsDetail>(
            url
        );
        try
        {
            using HttpResponseMessage response = await client.SendAsync(
                PatchRequest(url, new { blockResponseMode = mode })
            );
            response.EnsureSuccessStatusCode();
            JsonNode root = JsonNode.Parse(
                await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath)
            );
            Assert.Equal(
                mode,
                root["DnsServer"]["Filtering"]["BlockResponseMode"].GetValue<string>()
            );
        }
        finally
        {
            using HttpResponseMessage reset = await client.SendAsync(
                PatchRequest(url, new { blockResponseMode = original.BlockResponseMode.ToString() })
            );
            reset.EnsureSuccessStatusCode();
        }
    }

    /// <summary>
    ///     An invalid type rejects the whole patch, including other valid settings.
    /// </summary>
    [Theory]
    [InlineData("null")]
    [InlineData("\"AAAA\"")]
    [InlineData("[null]")]
    [InlineData("[28]")]
    [InlineData("[\"28\"]")]
    [InlineData("[\"A,MX\"]")]
    [InlineData("[\"AAAA\",\"unknown\"]")]
    [InlineData("[\"OPT\"]")]
    [InlineData("[\"TKEY\"]")]
    [InlineData("[\"TSIG\"]")]
    [InlineData("[\"AXFR\"]")]
    [InlineData("[\"IXFR\"]")]
    public async Task Patch_InvalidBlockedQueryTypes_RejectsEveryChange(string input)
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string file = factory.RuntimeConfigurationFilePath;
        string before = File.Exists(file) ? await File.ReadAllTextAsync(file) : null;
        using HttpResponseMessage response = await client.PatchAsJsonAsync(
            "/api/filtering-settings",
            new
            {
                enable = true,
                blockedQueryTypes = JsonSerializer.Deserialize<JsonElement>(input),
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("blockedQueryTypes", await response.Content.ReadAsStringAsync());
        Assert.Equal(before, File.Exists(file) ? await File.ReadAllTextAsync(file) : null);
    }

    /// <summary>
    ///     An undefined blocked response mode fails validation before it is saved.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnInvalidBlockResponseMode_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/filtering-settings", new { blockResponseMode = "NotARealMode" })
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Text that cannot be parsed as a sinkhole address is rejected.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnInvalidSinkholeAddressV4_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/filtering-settings", new { sinkholeAddressV4 = "not-an-ip" })
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     A valid IPv6 address is still rejected when submitted in the IPv4 sinkhole field.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnIpv6AddressForTheV4Field_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/filtering-settings", new { sinkholeAddressV4 = "::1" })
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     An empty filtering patch reports that there was nothing to write.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnEmptyBody_ReturnsOkWithoutWritingAnything()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/filtering-settings", new { })
        );
        response.EnsureSuccessStatusCode();

        RuntimeSettingsWriteResult result =
            await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
        Assert.Contains("nothing to change", result.Note, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Filtering settings cannot be read without authentication.
    /// </summary>
    [Fact]
    public async Task FilteringSettingsEndpoint_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/filtering-settings");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Pauses must last between one minute and one day.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1441)]
    public async Task Pause_DurationOutsideTheAllowedRange_ReturnsBadRequest(int durationMinutes)
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/filtering-settings/pause",
            new { durationMinutes }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Changing the deadline in either direction requires filtering settings write access.</summary>
    [Fact]
    public async Task PauseAndResume_WithoutWritePermission_ReturnForbidden()
    {
        using HttpClient admin = await CreateAuthenticatedClientAsync();
        string name = $"filter-pause-{Guid.NewGuid():N}";
        const string password = "Filtering-Test-Password-1234!";
        using HttpResponseMessage created = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(name, password, $"{name}@localhost.local", "Filtering Reader")
        );
        created.EnsureSuccessStatusCode();
        using HttpClient client = await CreateAuthenticatedClientAsync(name, password);
        using HttpResponseMessage pause = await client.PostAsJsonAsync(
            "/api/filtering-settings/pause",
            new { durationMinutes = 15 }
        );
        Assert.Equal(HttpStatusCode.Forbidden, pause.StatusCode);
        using HttpResponseMessage resume = await client.PostAsync(
            "/api/filtering-settings/resume",
            null
        );
        Assert.Equal(HttpStatusCode.Forbidden, resume.StatusCode);
    }
}
