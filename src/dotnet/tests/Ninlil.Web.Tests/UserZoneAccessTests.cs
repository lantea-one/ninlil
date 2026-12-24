using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises the zone boundary over HTTP on the shared SQLite host. Each case owns its
///     accounts and zones, and reuses signed-in clients across changes to their grants.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class UserZoneAccessTests(NinlilDnsWebApplicationFactory factory)
{
    private const string Password = "Zone-Scope-Only-1234!";

    /// <summary>The database applies the restriction to the page and count before paging.</summary>
    [Fact]
    public async Task List_RestrictedAccount_SeesOnlyGrantedZonesInNameOrder()
    {
        using HttpClient admin = await AdminAsync();
        Guid last = await ZoneAsync(admin, "z");
        Guid other = await ZoneAsync(admin, "m");
        Guid first = await ZoneAsync(admin, "a");
        (HttpClient reader, Guid id) = await AccountAsync(admin, [last, first], "zones:read");
        using (reader)
        {
            for (int skip = 0; skip < 3; skip++)
            {
                JsonElement page = await reader.GetFromJsonAsync<JsonElement>(
                    $"/api/zones?skip={skip}&take=1"
                );
                Assert.Equal(2, page.GetProperty("totalCount").GetInt32());
                JsonElement items = page.GetProperty("items");
                if (skip == 2)
                    Assert.Empty(items.EnumerateArray());
                else
                    Assert.Equal(
                        skip == 0 ? first : last,
                        Assert.Single(items.EnumerateArray()).GetProperty("id").GetGuid()
                    );
            }
            Assert.Equal(
                HttpStatusCode.OK,
                (await reader.GetAsync($"/api/zones/{first}")).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await reader.GetAsync($"/api/zones/{other}")).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await reader.DeleteAsync($"/api/zones/{first}")).StatusCode
            );
            await SetScopeAsync(admin, id, []);
            Assert.Equal(
                0,
                (await reader.GetFromJsonAsync<JsonElement>("/api/zones"))
                    .GetProperty("totalCount")
                    .GetInt32()
            );
            await SetScopeAsync(admin, id, null);
            Assert.Equal(
                HttpStatusCode.OK,
                (await reader.GetAsync($"/api/zones/{other}")).StatusCode
            );
        }
    }

    /// <summary>Permission checks remain mandatory even when a user has a grant.</summary>
    [Fact]
    public async Task Get_GrantWithoutPermission_RefusesZoneAccess()
    {
        using HttpClient admin = await AdminAsync();
        Guid zone = await ZoneAsync(admin);
        (HttpClient reader, _) = await AccountAsync(admin, [zone]);
        using (reader)
        {
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await reader.GetAsync("/api/zones")).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await reader.GetAsync($"/api/zones/{zone}")).StatusCode
            );
        }
    }

    /// <summary>IDs in a nested route refer to the record or key. Only its zone ID selects access.</summary>
    [Fact]
    public async Task NestedActions_WildcardUser_EnforcesParentBeforeBindingOrMutation()
    {
        using HttpClient admin = await AdminAsync();
        Guid allowed = await ZoneAsync(admin);
        Guid denied = await ZoneAsync(admin);
        (HttpClient writer, _) = await AccountAsync(admin, [allowed], "*");
        using (writer)
        {
            string path = $"/api/zones/{denied}";
            foreach (
                string resource in new[]
                {
                    "",
                    "/export",
                    "/records",
                    "/dnssec-keys",
                    "/catalog-members",
                    $"/records/{allowed}",
                    $"/dnssec-keys/{allowed}",
                }
            )
                Assert.Equal(
                    HttpStatusCode.NotFound,
                    (await writer.GetAsync(path + resource)).StatusCode
                );
            foreach (
                string resource in new[]
                {
                    "/records",
                    "/dnssec-keys",
                    "/import",
                    "/catalog-membership",
                    "/reconcile-ptr",
                    "/reconcile-caa",
                    "/scavenge",
                    $"/dnssec-keys/{allowed}/roll",
                    $"/dnssec-keys/{allowed}/confirm-parent-ds-updated",
                }
            )
                Assert.Equal(
                    HttpStatusCode.NotFound,
                    (await writer.PostAsJsonAsync(path + resource, new { })).StatusCode
                );
            foreach (
                string resource in new[] { "", $"/records/{allowed}", $"/dnssec-keys/{allowed}" }
            )
            {
                Assert.Equal(
                    HttpStatusCode.NotFound,
                    (await writer.PutAsJsonAsync(path + resource, new { })).StatusCode
                );
                Assert.Equal(
                    HttpStatusCode.NotFound,
                    (
                        await writer.PatchAsJsonAsync(path + resource, new { isDisabled = true })
                    ).StatusCode
                );
                Assert.Equal(
                    HttpStatusCode.NotFound,
                    (await writer.DeleteAsync(path + resource)).StatusCode
                );
            }
            Assert.False(
                (await admin.GetFromJsonAsync<JsonElement>(path))
                    .GetProperty("isDisabled")
                    .GetBoolean()
            );
            Assert.Equal(
                HttpStatusCode.NoContent,
                (
                    await writer.PatchAsJsonAsync(
                        $"/api/zones/{allowed}",
                        new { comments = "edited" }
                    )
                ).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.OK,
                (await writer.GetAsync($"/api/zones/{allowed}/dnssec-keys")).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.NoContent,
                (await writer.DeleteAsync($"/api/zones/{allowed}")).StatusCode
            );
            Assert.Equal(
                0,
                (await writer.GetFromJsonAsync<JsonElement>("/api/zones"))
                    .GetProperty("totalCount")
                    .GetInt32()
            );
        }
    }

    /// <summary>A static API token and the browser session both follow the current stored grant.</summary>
    [Fact]
    public async Task Records_ScopeChange_RevokesBothSessionAndTokenWithoutReissuingEither()
    {
        using HttpClient admin = await AdminAsync();
        Guid zone = await ZoneAsync(admin);
        string path = $"/api/zones/{zone}/records";
        (HttpClient writer, Guid id) = await AccountAsync(admin, null, "zones:read", "zones:write");
        using (writer)
        using (HttpClient token = factory.CreateClient())
        {
            JsonElement issued = await PostAsync(
                writer,
                "/api/api-tokens",
                new { name = "zone-scope", oneTime = false }
            );
            token.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "ApiToken",
                issued.GetProperty("rawToken").GetString()
            );
            await SetScopeAsync(admin, id, [zone]);
            JsonElement row = await PostAsync(
                token,
                path,
                new
                {
                    name = "@",
                    type = "A",
                    timeToLiveSeconds = 60,
                    data = new { address = "192.0.2.19" },
                }
            );
            string address = path + "/" + row.GetProperty("id").GetGuid();
            Assert.Equal(HttpStatusCode.OK, (await writer.GetAsync(address)).StatusCode);
            Assert.Equal(
                HttpStatusCode.OK,
                (await writer.GetAsync($"/api/zones/{zone}/export")).StatusCode
            );
            await SetScopeAsync(admin, id, []);
            foreach (HttpClient client in new[] { writer, token })
            {
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
                Assert.Equal(
                    HttpStatusCode.NotFound,
                    (await client.DeleteAsync(address)).StatusCode
                );
            }
            Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(address)).StatusCode);
        }
    }

    /// <summary>Creating a new authority or changing its identity requires an unrestricted administrator.</summary>
    [Fact]
    public async Task GlobalActions_RestrictedWildcard_RefusesCreationAndCrossZoneOperations()
    {
        using HttpClient admin = await AdminAsync();
        Guid zone = await ZoneAsync(admin);
        (HttpClient writer, Guid id) = await AccountAsync(admin, [zone], "*");
        using (writer)
        {
            string path = $"/api/zones/{zone}";
            foreach (
                string url in new[]
                {
                    "/api/zones",
                    "/api/zones/import",
                    "/api/zones/templates/active-directory",
                    path + "/catalog-membership",
                    path + "/reconcile-ptr",
                    "/api/backup",
                    "/api/users",
                    "/api/roles",
                }
            )
                Assert.Equal(
                    HttpStatusCode.Forbidden,
                    (await writer.PostAsJsonAsync(url, new { })).StatusCode
                );
            using MultipartFormDataContent form = new();
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await writer.PostAsync("/api/backup/restore", form)).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await writer.DeleteAsync(path + "/catalog-membership")).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (
                    await writer.PutAsJsonAsync(
                        $"/api/users/{id}",
                        new { allowedZoneIds = (Guid[])null }
                    )
                ).StatusCode
            );
            string name = $"rename-{Guid.NewGuid():N}.test";
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await writer.PutAsJsonAsync(path, new { name, type = "Primary" })).StatusCode
            );
            foreach (
                object change in new object[]
                {
                    new { name },
                    new { type = "Secondary" },
                    new { autoManagePtrRecords = true },
                    new { ptrIpv4PrefixLength = 25 },
                    new { cloudProviderCredentialId = Guid.NewGuid() },
                    new { cloudProviderZoneId = "external" },
                }
            )
                Assert.Equal(
                    HttpStatusCode.Forbidden,
                    (await writer.PatchAsJsonAsync(path, change)).StatusCode
                );
            Assert.NotEqual(
                name,
                (await admin.GetFromJsonAsync<JsonElement>(path)).GetProperty("name").GetString()
            );
        }
    }

    /// <summary>Scope editors can only link or edit a DNS registration target within their grants.</summary>
    [Fact]
    public async Task DhcpScope_WithPrivateZone_HidesReferenceAndRefusesWritesUntilGranted()
    {
        using HttpClient admin = await AdminAsync();
        Guid zone = await ZoneAsync(admin);
        (HttpClient writer, Guid id) = await AccountAsync(
            admin,
            [],
            "dhcpscopes:read",
            "dhcpscopes:write"
        );
        using (writer)
        {
            (string start, string end, _) = DhcpTestScopeRanges.NextIPv4();
            var body = new
            {
                name = $"grant-{Guid.NewGuid():N}",
                protocolVersion = "IPv4",
                rangeStartAddress = start,
                rangeEndAddress = end,
                subnetPrefixLength = 24,
                defaultLeaseDuration = "01:00:00",
                maxLeaseDuration = "7.00:00:00",
                dnsZoneId = zone,
            };
            const string scopes = "/api/dhcp-scopes";
            Assert.Equal(
                HttpStatusCode.BadRequest,
                (await writer.PostAsJsonAsync(scopes, body)).StatusCode
            );
            JsonElement scope = await PostAsync(admin, scopes, body);
            string path = scopes + "/" + scope.GetProperty("id").GetGuid();
            JsonElement hidden = await writer.GetFromJsonAsync<JsonElement>(path);
            Assert.True(
                !hidden.TryGetProperty("dnsZoneId", out JsonElement reference)
                    || reference.ValueKind == JsonValueKind.Null
            );
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await writer.PatchAsJsonAsync(path, new { dnsZoneId = (Guid?)null })).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await writer.PutAsJsonAsync(path, body)).StatusCode
            );
            Assert.Equal(HttpStatusCode.Forbidden, (await writer.DeleteAsync(path)).StatusCode);

            await SetScopeAsync(admin, id, [zone]);
            Assert.Equal(
                zone,
                (await writer.GetFromJsonAsync<JsonElement>(path))
                    .GetProperty("dnsZoneId")
                    .GetGuid()
            );
            (await writer.PutAsJsonAsync(path, body)).EnsureSuccessStatusCode();
            (await writer.DeleteAsync(path)).EnsureSuccessStatusCode();
        }
    }

    /// <summary>Catalog records drive provisioning on other authorities, even when the writer only changes one zone.</summary>
    [Theory]
    [InlineData("Catalog")]
    [InlineData("SecondaryCatalog")]
    public async Task Catalog_WithScopedWritePermission_OnlyAllowsReads(string type)
    {
        using HttpClient admin = await AdminAsync();
        Guid catalog = await ZoneAsync(admin, type: type);
        Guid member = await ZoneAsync(admin);
        (HttpClient writer, Guid id) = await AccountAsync(
            admin,
            [member],
            "zones:read",
            "zones:write"
        );
        using (writer)
        {
            if (type == "Catalog")
            {
                (
                    await admin.PostAsJsonAsync(
                        $"/api/zones/{member}/catalog-membership",
                        new ZoneCatalogMembershipRequest(catalog)
                    )
                ).EnsureSuccessStatusCode();
                ZoneDetail hidden = await writer.GetFromJsonAsync<ZoneDetail>(
                    $"/api/zones/{member}"
                );
                Assert.Null(hidden.MemberOfCatalogZoneId);
            }
            await SetScopeAsync(admin, id, [member, catalog]);
            string path = $"/api/zones/{catalog}";
            Assert.Equal(
                HttpStatusCode.OK,
                (await writer.GetAsync(path + "/catalog-members")).StatusCode
            );
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await writer.PatchAsJsonAsync(path, new { isDisabled = true })).StatusCode
            );
            foreach (string nested in new[] { "/records", "/import", "/dnssec-keys" })
                Assert.Equal(
                    HttpStatusCode.Forbidden,
                    (await writer.PostAsJsonAsync(path + nested, new { })).StatusCode
                );
            Assert.Equal(HttpStatusCode.Forbidden, (await writer.DeleteAsync(path)).StatusCode);
        }
    }

    /// <summary>Replacing a zone with another under the same name cannot transfer its grant.</summary>
    [Fact]
    public async Task Zone_RecreatedAfterScopedEditAndDelete_RequiresANewGrant()
    {
        using HttpClient admin = await AdminAsync();
        Guid zone = await ZoneAsync(admin);
        string path = $"/api/zones/{zone}";
        (HttpClient writer, _) = await AccountAsync(admin, [zone], "zones:read", "zones:write");
        using (writer)
        {
            (
                await writer.PatchAsJsonAsync(path, new { isDisabled = true })
            ).EnsureSuccessStatusCode();
            ZoneDetail detail = await writer.GetFromJsonAsync<ZoneDetail>(path);
            Assert.True(detail.IsDisabled);
            (await writer.DeleteAsync(path)).EnsureSuccessStatusCode();
            JsonElement replacement = await PostAsync(
                admin,
                "/api/zones",
                new { name = detail.Name, type = "Primary" }
            );
            Guid next = replacement.GetProperty("id").GetGuid();
            Assert.NotEqual(zone, next);
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await writer.GetAsync($"/api/zones/{next}")).StatusCode
            );
            Assert.Equal(
                0,
                (await writer.GetFromJsonAsync<JsonElement>("/api/zones"))
                    .GetProperty("totalCount")
                    .GetInt32()
            );
        }
    }

    private Task<HttpClient> AdminAsync() =>
        LoginAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );

    private async Task<HttpClient> LoginAsync(string name, string password)
    {
        HttpClient client = factory.CreateClient();
        JsonElement login = await PostAsync(
            client,
            "/api/auth/login",
            new LoginRequest(name, password)
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.GetProperty("accessToken").GetString()
        );
        return client;
    }

    private async Task<(HttpClient Client, Guid Id)> AccountAsync(
        HttpClient admin,
        Guid[] allowedZoneIds,
        params string[] permissions
    )
    {
        string userName = $"zone-grants-{Guid.NewGuid():N}";
        JsonElement user = await PostAsync(
            admin,
            "/api/users",
            new
            {
                userName,
                password = Password,
                email = userName + "@example.test",
                displayName = "Zone test",
                allowedZoneIds,
            }
        );
        Guid id = user.GetProperty("id").GetGuid();
        foreach (string permission in permissions)
            (
                await admin.PostAsJsonAsync($"/api/users/{id}/permissions", new { permission })
            ).EnsureSuccessStatusCode();
        return (await LoginAsync(userName, Password), id);
    }

    private static async Task SetScopeAsync(HttpClient admin, Guid id, Guid[] allowedZoneIds)
    {
        JsonElement user = await admin.GetFromJsonAsync<JsonElement>($"/api/users/{id}");
        (
            await admin.PutAsJsonAsync(
                $"/api/users/{id}",
                new
                {
                    email = user.GetProperty("email").GetString(),
                    displayName = "Zone test",
                    isDisabled = false,
                    allowedZoneIds,
                }
            )
        ).EnsureSuccessStatusCode();
    }

    private static async Task<Guid> ZoneAsync(
        HttpClient admin,
        string prefix = "grant",
        string type = "Primary"
    )
    {
        string name = $"{prefix}-{Guid.NewGuid():N}.example";
        JsonElement zone = await PostAsync(admin, "/api/zones", new { name, type });
        Guid id = zone.GetProperty("id").GetGuid();
        await PostAsync(
            admin,
            $"/api/zones/{id}/records",
            new
            {
                name = "@",
                type = "SOA",
                timeToLiveSeconds = 3600,
                data = new
                {
                    primaryNameServer = $"ns.{name}",
                    responsiblePersonMailbox = $"admin.{name}",
                    serial = 1,
                    refreshSeconds = 3600,
                    retrySeconds = 600,
                    expireSeconds = 604800,
                    minimumTtlSeconds = 300,
                },
            }
        );
        return id;
    }

    private static async Task<JsonElement> PostAsync(HttpClient client, string path, object body)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(path, body);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
