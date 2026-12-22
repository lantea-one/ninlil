using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Covers the discovered-client view of the client API using seeded state to distinguish
///     eligible, seen, and excluded clients.
/// </summary>
public partial class ClientCrudTests
{
    /// <summary>Discovered clients can be filtered by origin and acknowledgement state, with paging counts.</summary>
    [Fact]
    public async Task List_WithOriginDiscovered_ReturnsOnlyDiscoveredClients()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        Guid unseen = await AddDiscoveryClientAsync(DnsClientOriginEnum.Discovered, false);
        Guid seen = await AddDiscoveryClientAsync(DnsClientOriginEnum.Discovered, true);
        Guid manual = await AddDiscoveryClientAsync(DnsClientOriginEnum.Manual, false);
        List<ClientDetail> items = await ListClientsAsync(
            client,
            "&origin=Discovered&acknowledged=false"
        );
        Assert.Contains(items, item => item.Id == unseen);
        Assert.DoesNotContain(items, item => item.Id == seen || item.Id == manual);
        Assert.All(
            items,
            item =>
            {
                Assert.Equal(DnsClientOriginEnum.Discovered, item.Origin);
                Assert.False(item.IsAcknowledged);
            }
        );

        JsonElement summary = await client.GetFromJsonAsync<JsonElement>(
            "/api/clients/summary?origin=Discovered&acknowledged=false"
        );
        Assert.True(summary.TryGetProperty("discoveredCount", out JsonElement discovered));
        Assert.Equal(items.Count, summary.GetProperty("totalCount").GetInt32());
        Assert.Equal(items.Count, discovered.GetInt32());
    }

    /// <summary>Acknowledgement persists without changing origin and is idempotent.</summary>
    [Fact]
    public async Task Acknowledge_DiscoveredClient_PreservesOriginAndRemovesItFromNewDiscoveries()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        Guid id = await AddDiscoveryClientAsync(DnsClientOriginEnum.Discovered, false);
        JsonElement before = await client.GetFromJsonAsync<JsonElement>("/api/clients/summary");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using HttpResponseMessage response = await client.PostAsync(
                $"/api/clients/{id}/acknowledge",
                null
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(body.GetProperty("isAcknowledged").GetBoolean());
            Assert.Equal("Discovered", body.GetProperty("origin").GetString());
        }

        JsonElement saved = await client.GetFromJsonAsync<JsonElement>($"/api/clients/{id}");
        Assert.True(saved.GetProperty("isAcknowledged").GetBoolean());
        JsonElement after = await client.GetFromJsonAsync<JsonElement>("/api/clients/summary");
        Assert.Equal(
            before.GetProperty("discoveredCount").GetInt32() - 1,
            after.GetProperty("discoveredCount").GetInt32()
        );
        using HttpResponseMessage missing = await client.PostAsync(
            $"/api/clients/{Guid.NewGuid()}/acknowledge",
            null
        );
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    /// <summary>Read access alone cannot acknowledge a device.</summary>
    [Fact]
    public async Task Acknowledge_WithReadPermissionOnly_ReturnsForbidden()
    {
        using HttpClient admin = await CreateAuthenticatedClientAsync();
        Guid id = await AddDiscoveryClientAsync(DnsClientOriginEnum.Discovered, false);
        string name = $"discovery-reader-{Guid.NewGuid():N}";
        const string password = "Discovery-Test-Reader-123!";
        using HttpResponseMessage created = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(name, password, $"{name}@localhost.local", "Client reader")
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Guid userId = (await created.Content.ReadFromJsonAsync<UserSummary>()).Id;
        using HttpResponseMessage granted = await admin.PostAsJsonAsync(
            $"/api/users/{userId}/permissions",
            new UserPermissionRequest("clients:read")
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

        using HttpResponseMessage read = await client.GetAsync($"/api/clients/{id}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        using HttpResponseMessage denied = await client.PostAsync(
            $"/api/clients/{id}/acknowledge",
            null
        );
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    private async Task<Guid> AddDiscoveryClientAsync(DnsClientOriginEnum origin, bool acknowledged)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        DnsClientEntity client = new()
        {
            Id = Guid.NewGuid(),
            Origin = origin,
            IsAcknowledged = acknowledged,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };
        await scope.ServiceProvider.GetRequiredService<IDnsClientRepository>().AddAsync(client);
        await scope
            .ServiceProvider.GetRequiredService<IDnsClientAddressRepository>()
            .AddAsync(
                new DnsClientAddressEntity
                {
                    Id = Guid.NewGuid(),
                    ClientId = client.Id,
                    ClientIdentifier = $"02:ab:cd:{TestClientIdentifiers.Tail(3)}",
                    ProtocolVersion = InternetProtocolVersionEnum.IPv4,
                    CreatedAtUtc = client.CreatedAtUtc,
                    FirstSeenUtc = client.CreatedAtUtc,
                    LastSeenUtc = client.CreatedAtUtc,
                }
            );
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return client.Id;
    }
}
