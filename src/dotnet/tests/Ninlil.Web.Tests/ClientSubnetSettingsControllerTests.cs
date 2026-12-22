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
///     This class covers <see cref="ClientSubnetSettingsController" /> (EDNS Client Subnet) over
///     HTTP on the shared in-process host, signed in as the bootstrap administrator: the
///     compiled-in defaults, a patch checked by reading the host's temporary settings file
///     (<see cref="NinlilDnsWebApplicationFactory.RuntimeConfigurationFilePath" />), a bad
///     override address, and rejection without a token. Prefix lengths out of range are not
///     tested.
/// </summary>
[Collection(WebTestCollection.Name)]
public class ClientSubnetSettingsControllerTests(NinlilDnsWebApplicationFactory factory)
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
    ///     Pins the default disabled ECS state and the IPv4 and IPv6 source prefix lengths.
    /// </summary>
    [Fact]
    public async Task Get_ReturnsTheCompiledInDefaultsWhenNothingHasBeenConfigured()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/api/client-subnet-settings");
        response.EnsureSuccessStatusCode();

        ClientSubnetSettingsDetail detail =
            await response.Content.ReadFromJsonAsync<ClientSubnetSettingsDetail>();

        Assert.False(detail.Enable);
        Assert.Equal(24, detail.SourcePrefixLengthIPv4);
        Assert.Equal(56, detail.SourcePrefixLengthIPv6);
        Assert.Null(detail.OverrideAddress);
    }

    /// <summary>
    ///     Checks that editing client subnet settings persists the supplied values and reports that
    ///     they need no restart.
    /// </summary>
    [Fact]
    public async Task Patch_WithNewValues_WritesThemToTheConfigurationFile()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest(
                "/api/client-subnet-settings",
                new
                {
                    enable = true,
                    sourcePrefixLengthIPv4 = 20,
                    overrideAddress = "203.0.113.5",
                }
            )
        );
        response.EnsureSuccessStatusCode();

        RuntimeSettingsWriteResult result =
            await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
        Assert.Contains("no restart", result.Note, StringComparison.OrdinalIgnoreCase);

        JsonObject root = (JsonObject)
            JsonNode.Parse(await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath));
        JsonObject section = (JsonObject)root["DnsServer"]["ClientSubnet"];
        Assert.True(section["Enable"].GetValue<bool>());
        Assert.Equal(20, section["SourcePrefixLengthIPv4"].GetValue<byte>());
        Assert.Equal("203.0.113.5", section["OverrideAddress"].GetValue<string>());
    }

    /// <summary>
    ///     Rejects a malformed override address at the HTTP boundary.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnInvalidOverrideAddress_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/client-subnet-settings", new { overrideAddress = "not-an-ip" })
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Requires an authenticated caller for the client subnet settings route.
    /// </summary>
    [Fact]
    public async Task ClientSubnetSettingsEndpoint_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/client-subnet-settings");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
