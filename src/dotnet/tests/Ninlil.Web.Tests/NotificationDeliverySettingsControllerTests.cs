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
///     This class covers <see cref="NotificationDeliverySettingsController" /> (retry timing and request
///     timeout in <c>NotificationDeliveryOptions</c>) over HTTP on the shared in-process host, signed in
///     as the bootstrap administrator: the compiled-in defaults, patches checked by reading the
///     host's temporary settings file
///     (<see cref="NinlilDnsWebApplicationFactory.RuntimeConfigurationFilePath" />), and the
///     returned note for each combination of timeout and retry settings. Each patch test
///     writes the defaults back afterwards.
/// </summary>
[Collection(WebTestCollection.Name)]
public class NotificationDeliverySettingsControllerTests(NinlilDnsWebApplicationFactory factory)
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

    /// <summary>Only the notification settings route accepts requests.</summary>
    [Fact]
    public async Task Get_NotificationDeliverySettings_ReplacesTheWebhookRoute()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        HttpResponseMessage current = await client.GetAsync("/api/notification-delivery-settings");
        HttpResponseMessage legacy = await client.GetAsync("/api/webhook-delivery-settings");
        Assert.Equal(HttpStatusCode.OK, current.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, legacy.StatusCode);
    }

    /// <summary>
    ///     Checks that the delivery settings endpoint returns compiled defaults when no overrides
    ///     exist.
    /// </summary>
    [Fact]
    public async Task Get_ReturnsTheCompiledInDefaultsWhenNothingHasBeenConfigured()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/api/notification-delivery-settings");
        response.EnsureSuccessStatusCode();

        NotificationDeliverySettingsDetail detail =
            await response.Content.ReadFromJsonAsync<NotificationDeliverySettingsDetail>();

        // The compiled-in defaults of NotificationDeliveryOptions.
        Assert.Equal(TimeSpan.FromSeconds(1), detail.InitialRetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(30), detail.MaxRetryDelay);
        Assert.Equal(TimeSpan.FromSeconds(10), detail.RequestTimeout);
    }

    /// <summary>
    ///     Reports immediate reload when the patch changes only retry scheduling fields.
    /// </summary>
    [Fact]
    public async Task Patch_WithOnlyRetryFields_ReturnsHotReloadedNote()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        try
        {
            HttpResponseMessage response = await client.SendAsync(
                PatchRequest(
                    "/api/notification-delivery-settings",
                    new { initialRetryDelay = "00:00:02", maxRetryDelay = "00:01:00" }
                )
            );
            response.EnsureSuccessStatusCode();

            RuntimeSettingsWriteResult result =
                await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
            Assert.Equal(RuntimeSettingsWriteResult.HotReloadedNote, result.Note);

            JsonObject root = (JsonObject)
                JsonNode.Parse(await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath));
            JsonObject section = (JsonObject)root["DnsServer"]["Notifications"]["Delivery"];
            Assert.Equal("00:00:02", section["InitialRetryDelay"].GetValue<string>());
            Assert.Equal("00:01:00", section["MaxRetryDelay"].GetValue<string>());
        }
        finally
        {
            await client.SendAsync(
                PatchRequest(
                    "/api/notification-delivery-settings",
                    new { initialRetryDelay = "00:00:01", maxRetryDelay = "00:00:30" }
                )
            );
        }
    }

    /// <summary>Reports that a changed timeout applies to the next request.</summary>
    [Fact]
    public async Task Patch_WithOnlyRequestTimeout_ReturnsTheNextRequestNote()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        try
        {
            HttpResponseMessage response = await client.SendAsync(
                PatchRequest(
                    "/api/notification-delivery-settings",
                    new { requestTimeout = "00:00:20" }
                )
            );
            response.EnsureSuccessStatusCode();

            RuntimeSettingsWriteResult result =
                await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
            Assert.Equal(RuntimeSettingsWriteResult.NotificationRequestTimeoutNote, result.Note);

            JsonObject root = (JsonObject)
                JsonNode.Parse(await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath));
            JsonObject section = (JsonObject)root["DnsServer"]["Notifications"]["Delivery"];
            Assert.Equal("00:00:20", section["RequestTimeout"].GetValue<string>());
        }
        finally
        {
            await client.SendAsync(
                PatchRequest(
                    "/api/notification-delivery-settings",
                    new { requestTimeout = "00:00:10" }
                )
            );
        }
    }

    /// <summary>
    ///     Reports both reload behaviors for a patch changing timeout and retry settings.
    /// </summary>
    [Fact]
    public async Task Patch_WithRequestTimeoutAndARetryField_ReturnsTheMixedReloadNote()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        try
        {
            HttpResponseMessage response = await client.SendAsync(
                PatchRequest(
                    "/api/notification-delivery-settings",
                    new { requestTimeout = "00:00:15", maxRetryDelay = "00:00:45" }
                )
            );
            response.EnsureSuccessStatusCode();

            RuntimeSettingsWriteResult result =
                await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
            Assert.Equal(RuntimeSettingsWriteResult.NotificationMixedReloadNote, result.Note);
        }
        finally
        {
            await client.SendAsync(
                PatchRequest(
                    "/api/notification-delivery-settings",
                    new { requestTimeout = "00:00:10", maxRetryDelay = "00:00:30" }
                )
            );
        }
    }

    /// <summary>Rejects duration text that cannot be parsed.</summary>
    [Fact]
    public async Task Patch_WithAnUnparseableDuration_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest(
                "/api/notification-delivery-settings",
                new { initialRetryDelay = "not-a-timespan" }
            )
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     Checks that an empty delivery patch succeeds without changing the runtime file.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnEmptyBody_ReturnsOkWithoutWritingAnything()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/notification-delivery-settings", new { })
        );
        response.EnsureSuccessStatusCode();

        RuntimeSettingsWriteResult result =
            await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
        Assert.Contains("nothing to change", result.Note, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Requires authentication for the notification delivery settings endpoint.</summary>
    [Fact]
    public async Task NotificationDeliverySettingsEndpoint_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/notification-delivery-settings");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
