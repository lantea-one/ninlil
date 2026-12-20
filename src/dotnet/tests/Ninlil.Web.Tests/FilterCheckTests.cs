using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Server.Filtering;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Checks filter explanations over authenticated HTTP on the shared host.
///     A local list with no assignments distinguishes the all-lists view from a client check.
/// </summary>
[Collection(WebTestCollection.Name)]
public class FilterCheckTests(NinlilDnsWebApplicationFactory factory)
{
    private const string Route = "/api/filter-check";

    /// <summary>Only a list reader can obtain policy matches.</summary>
    [Fact]
    public async Task Check_WithoutReadPermission_IsForbidden()
    {
        using HttpClient client = await CreateUnprivilegedClientAsync();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Route,
            new { domain = "example.test" }
        );
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Rejects empty, overlong and malformed names and invalid client addresses.</summary>
    [Fact]
    public async Task Check_InvalidInput_ReturnsBadRequest()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        foreach (
            string domain in new[]
            {
                " ",
                ".",
                "a..test",
                "https://example.test",
                new string('x', 254),
            }
        )
        {
            using HttpResponseMessage invalid = await client.PostAsJsonAsync(Route, new { domain });
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Route,
            new { domain = "example.test", clientAddress = "host.test" }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Testing an unassigned list reports the matching rule without attaching it to clients.</summary>
    [Fact]
    public async Task Check_AllLists_IncludesAnUnassignedDomainListOnlyWhenRequested()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string domain = $"explain-{Guid.NewGuid():N}.test";
        using HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/filter-lists",
            new
            {
                name = domain,
                kind = "Domain",
                action = "Block",
                source = "Local",
                appliesToAllClients = false,
            }
        );
        create.EnsureSuccessStatusCode();
        Guid id = (await create.Content.ReadFromJsonAsync<FilterListDetail>()).Id;
        IOptionsMonitorCache<DnsFilterOptions> cache = factory.Services.GetRequiredService<
            IOptionsMonitorCache<DnsFilterOptions>
        >();
        cache.TryRemove(Microsoft.Extensions.Options.Options.DefaultName);
        cache.TryAdd(
            Microsoft.Extensions.Options.Options.DefaultName,
            new DnsFilterOptions { Enable = true }
        );
        try
        {
            using HttpResponseMessage add = await client.PostAsJsonAsync(
                $"/api/filter-lists/{id}/entries",
                new { value = domain }
            );
            add.EnsureSuccessStatusCode();
            using HttpResponseMessage check = await client.PostAsJsonAsync(
                Route,
                new { domain = $"www.{domain}.", allLists = true }
            );
            check.EnsureSuccessStatusCode();
            JsonElement result = await check.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(result.GetProperty("filteringEnabled").GetBoolean());
            Assert.Equal("Blocked", result.GetProperty("verdict").GetString());
            JsonElement match = Assert.Single(
                result.GetProperty("matches").EnumerateArray(),
                m => m.GetProperty("listId").GetGuid() == id
            );
            Assert.Equal(domain, match.GetProperty("listName").GetString());
            Assert.Equal("Block", match.GetProperty("action").GetString());
            Assert.Equal(domain, match.GetProperty("rule").GetString().TrimEnd('.'));
            Assert.False(match.GetProperty("cancelledByException").GetBoolean());

            using HttpResponseMessage scoped = await client.PostAsJsonAsync(
                Route,
                new { domain, clientAddress = "192.0.2.123" }
            );
            scoped.EnsureSuccessStatusCode();
            JsonElement scopedResult = await scoped.Content.ReadFromJsonAsync<JsonElement>();
            Assert.DoesNotContain(
                scopedResult.GetProperty("matches").EnumerateArray(),
                m => m.GetProperty("listId").GetGuid() == id
            );
        }
        finally
        {
            cache.TryRemove(Microsoft.Extensions.Options.Options.DefaultName);
            using HttpResponseMessage removed = await client.DeleteAsync($"/api/filter-lists/{id}");
            removed.EnsureSuccessStatusCode();
        }
    }

    /// <summary>A registered client's pause overrides domain policy without disclosing its identifier.</summary>
    [Fact]
    public async Task Check_PausedClient_ReturnsOnlyTheScheduleKind()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        const string address = "203.0.113.173";
        string identifier = $"aa:17:be:{TestClientIdentifiers.Tail(3)}";
        using HttpResponseMessage created = await client.PostAsJsonAsync(
            "/api/clients",
            new { clientIdentifier = identifier, protocolVersion = "IPv4" }
        );
        created.EnsureSuccessStatusCode();
        Guid id = (await created.Content.ReadFromJsonAsync<ClientDetail>()).Id;
        Guid? mappingId = null;
        try
        {
            using HttpResponseMessage mapped = await client.PostAsJsonAsync(
                "/api/client-static-address-mappings",
                new
                {
                    cidr = $"{address}/32",
                    clientIdentifier = identifier,
                    protocolVersion = "IPv4",
                }
            );
            mapped.EnsureSuccessStatusCode();
            mappingId = (
                await mapped.Content.ReadFromJsonAsync<DnsClientStaticAddressMappingDetail>()
            ).Id;
            using HttpResponseMessage pause = await client.PostAsJsonAsync(
                $"/api/clients/{id}/pause",
                new { durationMinutes = 5 }
            );
            pause.EnsureSuccessStatusCode();

            using HttpResponseMessage check = await client.PostAsJsonAsync(
                Route,
                new { domain = "pause.example.test", clientAddress = address }
            );
            check.EnsureSuccessStatusCode();
            JsonElement result = await check.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Blocked", result.GetProperty("verdict").GetString());
            Assert.Equal("ClientPause", result.GetProperty("scheduleBlock").GetString());
            Assert.DoesNotContain(id.ToString(), result.GetRawText());
            Assert.DoesNotContain(identifier, result.GetRawText());
        }
        finally
        {
            if (mappingId.HasValue)
                (
                    await client.DeleteAsync($"/api/client-static-address-mappings/{mappingId}")
                ).Dispose();
            (await client.DeleteAsync($"/api/clients/{id}")).Dispose();
        }
    }

    private async Task<HttpClient> CreateAuthenticatedClientAsync(
        string userName = null,
        string password = null
    )
    {
        HttpClient client = factory.CreateClient();

        using HttpResponseMessage loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(
                userName ?? NinlilDnsWebApplicationFactory.AdminUserName,
                password ?? NinlilDnsWebApplicationFactory.AdminPassword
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

    /// <summary>
    ///     This method signs in as a freshly created user holding no permissions at all.
    /// </summary>
    private async Task<HttpClient> CreateUnprivilegedClientAsync()
    {
        using HttpClient adminClient = await CreateAuthenticatedClientAsync();
        string userName = $"filter-check-{Guid.NewGuid():N}";
        const string password = "Dns-Cache-Test-Password-1234!";

        using HttpResponseMessage createResponse = await adminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(userName, password, $"{userName}@localhost.local", "Filter Check")
        );
        createResponse.EnsureSuccessStatusCode();

        return await CreateAuthenticatedClientAsync(userName, password);
    }
}
