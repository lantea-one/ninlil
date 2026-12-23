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
///     This class covers <see cref="IdentitySettingsController" /> (the ASP.NET Core Identity
///     password policy) over HTTP on the shared in-process host, signed in as the
///     bootstrap administrator: the compiled-in defaults, a patch checked by reading the host's
///     temporary settings file (<see cref="NinlilDnsWebApplicationFactory.RuntimeConfigurationFilePath" />)
///     and the returned note, and input validation. Values that the password generator cannot
///     meet, such as a required length above 24, are not tested.
/// </summary>
[Collection(WebTestCollection.Name)]
public class IdentitySettingsControllerTests(NinlilDnsWebApplicationFactory factory)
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
    ///     Checks that the identity endpoint returns its compiled defaults without configured
    ///     overrides.
    /// </summary>
    [Fact]
    public async Task Get_ReturnsTheCompiledInDefaultsWhenNothingHasBeenConfigured()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/api/identity-settings");
        response.EnsureSuccessStatusCode();

        IdentitySettingsDetail detail =
            await response.Content.ReadFromJsonAsync<IdentitySettingsDetail>();

        // The compiled-in defaults from ServiceCollectionIdentityExtension.
        Assert.Equal(12, detail.RequiredLength);
        Assert.True(detail.RequireDigit);
        Assert.True(detail.RequireLowercase);
        Assert.True(detail.RequireUppercase);
        Assert.True(detail.RequireNonAlphanumeric);
        Assert.True(detail.RequireEmailChangeConfirmation);
    }

    /// <summary>Checks the response JSON directly so deserialization cannot hide extra fields.</summary>
    [Theory]
    [InlineData("defaultLockoutTimeSpan")]
    [InlineData("maxFailedAccessAttempts")]
    [InlineData("allowedForNewUsers")]
    public async Task Get_LockoutField_IsAbsent(string field)
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        JsonObject settings = await client.GetFromJsonAsync<JsonObject>("/api/identity-settings");
        Assert.False(settings.ContainsKey(field));
    }

    private async Task<string> ReadSettingsFileAsync() =>
        File.Exists(factory.RuntimeConfigurationFilePath)
            ? await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath)
            : null;

    /// <summary>
    ///     Checks that a valid identity settings patch persists the new configuration values.
    /// </summary>
    [Fact]
    public async Task Patch_WithNewValues_WritesThemToTheConfigurationFile()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        string before = await ReadSettingsFileAsync();
        try
        {
            HttpResponseMessage response = await client.SendAsync(
                PatchRequest(
                    "/api/identity-settings",
                    new
                    {
                        requiredLength = 16,
                        allowedForNewUsers = false,
                        maxFailedAccessAttempts = 3,
                        defaultLockoutTimeSpan = "00:30:00",
                    }
                )
            );
            response.EnsureSuccessStatusCode();

            RuntimeSettingsWriteResult result =
                await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
            Assert.Equal(RuntimeSettingsWriteResult.HotReloadedNote, result.Note);

            // Only the file is checked; a GET would still show the old values (see
            // NinlilDnsWebApplicationFactory.RuntimeConfigurationFilePath). The hot reload is
            // covered by IdentityOptionsMonitorProxyHotReloadTests in Ninlil.Dns.Identity.Tests.
            JsonObject root = (JsonObject)
                JsonNode.Parse(await File.ReadAllTextAsync(factory.RuntimeConfigurationFilePath));
            JsonObject identity = (JsonObject)root["Identity"];
            Assert.Equal(16, identity["Password"]["RequiredLength"].GetValue<int>());
            JsonNode original = before is null ? null : JsonNode.Parse(before);
            Assert.True(
                JsonNode.DeepEquals(original?["Identity"]?["Lockout"], identity["Lockout"])
            );
        }
        finally
        {
            if (before is not null)
                await File.WriteAllTextAsync(factory.RuntimeConfigurationFilePath, before);
            else if (File.Exists(factory.RuntimeConfigurationFilePath))
                File.Delete(factory.RuntimeConfigurationFilePath);
        }
    }

    /// <summary>Rejects a password minimum length of zero.</summary>
    [Fact]
    public async Task Patch_WithARequiredLengthOfZero_ReturnsBadRequest()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/identity-settings", new { requiredLength = 0 })
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>
    ///     A patch containing only removed fields has the same response as an unknown field,
    ///     even when the values would fail validation as a duration, count or switch.
    /// </summary>
    [Theory]
    [InlineData("defaultLockoutTimeSpan", "not-a-timespan")]
    [InlineData("defaultLockoutTimeSpan", "-00:00:01")]
    [InlineData("defaultLockoutTimeSpan", "36501.00:00:00")]
    [InlineData("defaultLockoutTimeSpan", 900)]
    [InlineData("maxFailedAccessAttempts", 0)]
    [InlineData("allowedForNewUsers", 1)]
    [InlineData("defaultLockoutTimeSpan", "00:00:00")]
    [InlineData("defaultLockoutTimeSpan", "36500.00:00:00")]
    [InlineData("maxFailedAccessAttempts", 1)]
    [InlineData("allowedForNewUsers", true)]
    public async Task Patch_OnlyLockoutField_MatchesUnknownFieldWithoutWriting(
        string field,
        object value
    )
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string before = await ReadSettingsFileAsync();
        HttpResponseMessage unknown = await client.SendAsync(
            PatchRequest("/api/identity-settings", new { unknownField = value })
        );
        HttpResponseMessage response = await client.SendAsync(
            PatchRequest(
                "/api/identity-settings",
                new Dictionary<string, object> { [field] = value }
            )
        );
        Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
        Assert.Equal(unknown.StatusCode, response.StatusCode);
        Assert.Equal(
            await unknown.Content.ReadAsStringAsync(),
            await response.Content.ReadAsStringAsync()
        );
        Assert.Equal(before, await ReadSettingsFileAsync());
    }

    /// <summary>
    ///     Checks that an empty identity patch succeeds without changing the runtime file.
    /// </summary>
    [Fact]
    public async Task Patch_WithAnEmptyBody_ReturnsOkWithoutWritingAnything()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.SendAsync(
            PatchRequest("/api/identity-settings", new { })
        );
        response.EnsureSuccessStatusCode();

        RuntimeSettingsWriteResult result =
            await response.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
        Assert.Contains("nothing to change", result.Note, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Requires authentication before reading identity settings.</summary>
    [Fact]
    public async Task IdentitySettingsEndpoint_WithoutAToken_ReturnsUnauthorized()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/identity-settings");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
