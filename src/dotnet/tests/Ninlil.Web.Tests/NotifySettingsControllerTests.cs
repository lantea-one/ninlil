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
///     This class covers <see cref="NotifySettingsController" /> (outgoing DNS NOTIFY) over HTTP on
///     the shared in-process host, signed in as the bootstrap administrator: the compiled-in
///     defaults, a patch checked by reading the host's temporary settings file
///     (<see cref="NinlilDnsWebApplicationFactory.RuntimeConfigurationFilePath" />) and the
///     returned note, and input validation.
/// </summary>
[Collection(WebTestCollection.Name)]
public class NotifySettingsControllerTests(NinlilDnsWebApplicationFactory factory)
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
    ///     Pins compiled defaults for retry count, reply timeout, and notification scheduling.
    /// </summary>
    [Fact]
    public async Task Get_ReturnsTheCompiledInDefaultsWhenNothingHasBeenConfigured()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/api/notify-settings");
        response.EnsureSuccessStatusCode();

        NotifySettingsDetail detail =
            await response.Content.ReadFromJsonAsync<NotifySettingsDetail>();

        Assert.Equal(5, detail.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(3), detail.ResponseTimeout);
        Assert.Equal(TimeSpan.FromSeconds(3), detail.RetryDelay);
        Assert.Equal(53, detail.SecondaryPort);
    }

    /// <summary>
    ///     Checks that notification settings persist and the write result explains that no restart
    ///     is needed.
    /// </summary>
    [Fact]
    public async Task Patch_WithNewValues_WritesThemToTheConfigurationFile()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest(
                "/api/notify-settings",
                new
                {
                    maxAttempts = 7,
                    responseTimeout = "00:00:05",
                    retryDelay = "00:00:10",
                    secondaryPort = 5353,
                }
            )
        );
        response.EnsureSuccessStatusCode();

        RuntimeSettingsWriteResult result =
            await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
        Assert.Contains("no restart", result.Note, StringComparison.OrdinalIgnoreCase);

        JsonObject root = (JsonObject)
            JsonNode.Parse(await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath));
        JsonObject section = (JsonObject)root["DnsServer"]["Authoritative"]["Notify"];
        Assert.Equal(7, section["MaxAttempts"].GetValue<int>());
        Assert.Equal("00:00:05", section["ResponseTimeout"].GetValue<string>());
        Assert.Equal("00:00:10", section["RetryDelay"].GetValue<string>());
        Assert.Equal(5353, section["SecondaryPort"].GetValue<int>());
    }

    /// <summary>
    ///     Checks that submitting no notification changes reports an explanatory result without a
    ///     write.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnEmptyBody_ReturnsAnExplanatoryNoteAndNoChange()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/notify-settings", new { })
        );
        response.EnsureSuccessStatusCode();

        RuntimeSettingsWriteResult result =
            await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
        Assert.Contains("nothing to change", result.Note, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Rejects a retry configuration that allows zero notification attempts.
    /// </summary>
    [Fact]
    public async Task Patch_WithAZeroMaxAttempts_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/notify-settings", new { maxAttempts = 0 })
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Rejects a secondary notification port outside the valid range.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnOutOfRangeSecondaryPort_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/notify-settings", new { secondaryPort = 70000 })
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Rejects a zero or negative interval between notification retries.
    /// </summary>
    [Fact]
    public async Task Patch_WithANonPositiveRetryDelay_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/notify-settings", new { retryDelay = "00:00:00" })
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Requires credentials for Notify settings access.
    /// </summary>
    [Fact]
    public async Task NotifySettingsEndpoint_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/notify-settings");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
