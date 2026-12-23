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
///     This class covers <see cref="DnsCookieSettingsController" /> (DNS Cookies, RFC 7873) over
///     HTTP on the shared in-process host, signed in as the bootstrap administrator: the
///     compiled-in defaults, a patch checked by reading the host's temporary settings file
///     (<see cref="NinlilDnsWebApplicationFactory.RuntimeConfigurationFilePath" />), and a bad
///     duration. The returned note is compared with
///     <see cref="RuntimeSettingsWriteResult.RestartRequiredNote" />.
/// </summary>
[Collection(WebTestCollection.Name)]
public class DnsCookieSettingsControllerTests(NinlilDnsWebApplicationFactory factory)
{
    private async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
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
    ///     Pins the defaults that enable DNS Cookie support without requiring cookies on queries.
    /// </summary>
    [Fact]
    public async Task Get_ReturnsTheCompiledInDefaultsWhenNothingHasBeenConfigured()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/api/dns-cookie-settings");
        response.EnsureSuccessStatusCode();

        DnsCookieSettingsDetail detail =
            await response.Content.ReadFromJsonAsync<DnsCookieSettingsDetail>();

        Assert.True(detail.Enable);
        Assert.False(detail.Require);
    }

    /// <summary>
    ///     Checks that cookie changes persist and report clearly that a service restart is needed.
    /// </summary>
    [Fact]
    public async Task Patch_WithNewValues_WritesThemToTheConfigurationFile()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest(
                "/api/dns-cookie-settings",
                new { require = true, secretRotationInterval = "12:00:00" }
            )
        );
        response.EnsureSuccessStatusCode();

        RuntimeSettingsWriteResult result =
            await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
        Assert.Equal(RuntimeSettingsWriteResult.RestartRequiredNote, result.Note);

        JsonObject root = (JsonObject)
            JsonNode.Parse(await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath));
        JsonObject section = (JsonObject)root["DnsServer"]["Cookies"];
        Assert.True(section["Require"].GetValue<bool>());
        Assert.Equal("12:00:00", section["SecretRotationInterval"].GetValue<string>());
    }

    /// <summary>
    ///     Rejects a cookie setting whose duration cannot be parsed.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnInvalidDuration_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest(
                "/api/dns-cookie-settings",
                new { secretRotationInterval = "not-a-timespan" }
            )
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Requires credentials for the DNS Cookie settings route.
    /// </summary>
    [Fact]
    public async Task DnsCookieSettingsEndpoint_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/dns-cookie-settings");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
