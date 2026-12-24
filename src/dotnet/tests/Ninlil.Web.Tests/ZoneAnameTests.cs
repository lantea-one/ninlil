using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Exercises apex ANAME settings over HTTP against the shared host and its zone store.</summary>
[Collection(WebTestCollection.Name)]
public sealed class ZoneAnameTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>Reads the canonical setting after each write and clears it with a merge patch.</summary>
    [Fact]
    public async Task ZoneWrites_WithAnameTarget_RoundTripReplaceAndClear()
    {
        using HttpClient client = await SignInAsync();
        string name = $"aname-{Guid.NewGuid():N}.example";
        using HttpResponseMessage created = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name,
                type = "Primary",
                anameTarget = "Target.Example",
            }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonElement body = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("target.example.", TargetOf(body));

        string path = $"/api/zones/{body.GetProperty("id").GetGuid()}";
        Assert.Equal("target.example.", TargetOf(await client.GetFromJsonAsync<JsonElement>(path)));

        using HttpResponseMessage replaced = await client.PutAsJsonAsync(
            path,
            new
            {
                name,
                type = "Primary",
                anameTarget = "replacement.example.",
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, replaced.StatusCode);

        using HttpResponseMessage comments = await client.PatchAsJsonAsync(
            path,
            new { comments = "Leave the apex alias in place." }
        );
        Assert.Equal(HttpStatusCode.NoContent, comments.StatusCode);
        Assert.Equal(
            "replacement.example.",
            TargetOf(await client.GetFromJsonAsync<JsonElement>(path))
        );

        using HttpResponseMessage patched = await client.PatchAsJsonAsync(
            path,
            new { anameTarget = "Another.Example" }
        );
        Assert.Equal(HttpStatusCode.NoContent, patched.StatusCode);
        Assert.Equal(
            "another.example.",
            TargetOf(await client.GetFromJsonAsync<JsonElement>(path))
        );

        using HttpResponseMessage cleared = await client.PatchAsJsonAsync(
            path,
            new { anameTarget = (string)null, isDnssecSigned = true }
        );
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        Assert.Null(TargetOf(await client.GetFromJsonAsync<JsonElement>(path)));
    }

    /// <summary>Rejects unsafe targets and zone types that cannot synthesize apex answers.</summary>
    [Theory]
    [InlineData("Primary", false, "*.example")]
    [InlineData("Primary", false, ".")]
    [InlineData("Primary", false, " ")]
    [InlineData("Primary", false, "target..example")]
    [InlineData("Primary", false, "tärgét.example")]
    [InlineData("Primary", true, "target.example.")]
    [InlineData("Secondary", false, "target.example.")]
    [InlineData("CloudPrimary", false, "target.example.")]
    public async Task Create_WithInvalidAname_ReturnsBadRequest(
        string type,
        bool isDnssecSigned,
        string anameTarget
    )
    {
        using HttpClient client = await SignInAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name = $"aname-{Guid.NewGuid():N}.example",
                type,
                isDnssecSigned,
                anameTarget,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>A patch must validate the resulting zone settings together.</summary>
    [Fact]
    public async Task ZoneWrites_ThatWouldInvalidateAname_RejectAndPreserveIt()
    {
        using HttpClient client = await SignInAsync();
        string name = $"aname-{Guid.NewGuid():N}.example";
        string target = $"target-{Guid.NewGuid():N}.example.";
        using HttpResponseMessage created = await client.PostAsJsonAsync(
            "/api/zones",
            new
            {
                name,
                type = "Primary",
                anameTarget = target,
            }
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        JsonElement body = await created.Content.ReadFromJsonAsync<JsonElement>();
        string path = $"/api/zones/{body.GetProperty("id").GetGuid()}";

        object[] invalidPatches =
        [
            new { isDnssecSigned = true },
            new { type = "Secondary" },
            new { name = target },
            new { anameTarget = $"{name.ToUpperInvariant()}." },
            new { anameTarget = 15 },
        ];
        foreach (object patch in invalidPatches)
        {
            using HttpResponseMessage rejected = await client.PatchAsJsonAsync(path, patch);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        }

        using HttpResponseMessage replaced = await client.PutAsJsonAsync(
            path,
            new
            {
                name,
                type = "Primary",
                anameTarget = name,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, replaced.StatusCode);
        Assert.Equal(target, TargetOf(await client.GetFromJsonAsync<JsonElement>(path)));
    }

    private static string TargetOf(JsonElement zone) =>
        zone.TryGetProperty("anameTarget", out JsonElement target) ? target.GetString() : null;

    private async Task<HttpClient> SignInAsync()
    {
        HttpClient client = factory.CreateClient();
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
}
