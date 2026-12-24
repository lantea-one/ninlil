using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Exercises zone grant assignment, clearing and permission checks through the administrative user API.</summary>
[Collection(WebTestCollection.Name)]
public sealed class UserZoneGrantAdministrationTests(NinlilDnsWebApplicationFactory factory)
{
    private const string Password = "Fixture-Only-Password245!";

    private static string NewName() => $"zone-user-{Guid.NewGuid():N}";

    private async Task<HttpClient> SignInAsync(string name, string password)
    {
        HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(name, password)
        );
        response.EnsureSuccessStatusCode();
        LoginResponse login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );
        return client;
    }

    private Task<HttpClient> AdminAsync() =>
        SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );

    private static async Task<Guid> ZoneAsync(HttpClient admin)
    {
        using HttpResponseMessage response = await admin.PostAsJsonAsync(
            "/api/zones",
            new { name = $"{NewName()}.test", type = "Primary" }
        );
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
    }

    private static async Task<Guid> NewUserAsync(HttpClient admin, string name)
    {
        using HttpResponseMessage response = await admin.PostAsJsonAsync(
            "/api/users",
            new
            {
                userName = name,
                email = $"{NewName()}@example.test",
                password = Password,
            }
        );
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
    }

    private static async Task<JsonElement> GrantsAsync(HttpClient admin, Guid id)
    {
        JsonElement user = await admin.GetFromJsonAsync<JsonElement>($"/api/users/{id}");
        Assert.True(user.TryGetProperty("allowedZoneIds", out JsonElement grants));
        return grants;
    }

    /// <summary>An empty list restricts all zones. Omission preserves a scope, while explicit null restores unrestricted access.</summary>
    [Fact]
    public async Task GrantWrites_AllThreeScopeStates_RoundTripAndPreserveOmittedFields()
    {
        using HttpClient admin = await AdminAsync();
        Guid zone = await ZoneAsync(admin);
        using HttpResponseMessage created = await admin.PostAsJsonAsync(
            "/api/users",
            new
            {
                userName = NewName(),
                email = $"{NewName()}@example.test",
                password = Password,
                allowedZoneIds = new[] { zone },
            }
        );
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        Guid id = (await created.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        string path = $"/api/users/{id}";
        Assert.Equal(
            zone,
            Assert.Single((await GrantsAsync(admin, id)).EnumerateArray()).GetGuid()
        );
        (
            await admin.PutAsJsonAsync(
                path,
                new { displayName = "Updated", email = $"{NewName()}@example.test" }
            )
        ).EnsureSuccessStatusCode();
        Assert.Equal(
            zone,
            Assert.Single((await GrantsAsync(admin, id)).EnumerateArray()).GetGuid()
        );
        (
            await admin.PutAsJsonAsync(
                path,
                new { email = $"{NewName()}@example.test", allowedZoneIds = Array.Empty<Guid>() }
            )
        ).EnsureSuccessStatusCode();
        Assert.Empty((await GrantsAsync(admin, id)).EnumerateArray());
        (
            await admin.PutAsJsonAsync(
                path,
                new { email = $"{NewName()}@example.test", allowedZoneIds = (Guid[])null }
            )
        ).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await GrantsAsync(admin, id)).ValueKind);
    }

    /// <summary>Malformed, unknown and duplicate identifiers never create an account.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("empty-id")]
    [InlineData("duplicate")]
    [InlineData("over-limit")]
    public async Task Create_InvalidGrantList_RejectsTheRequest(string kind)
    {
        using HttpClient admin = await AdminAsync();
        Guid[] ids = kind switch
        {
            "missing" => [Guid.NewGuid()],
            "empty-id" => [Guid.Empty],
            "duplicate" => Enumerable.Repeat(await ZoneAsync(admin), 2).ToArray(),
            _ => Enumerable.Range(0, 501).Select(_ => Guid.NewGuid()).ToArray(),
        };
        using HttpResponseMessage response = await admin.PostAsJsonAsync(
            "/api/users",
            new
            {
                userName = NewName(),
                email = $"{NewName()}@example.test",
                password = Password,
                allowedZoneIds = ids,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>An administrator cannot accidentally restrict their own account.</summary>
    [Fact]
    public async Task Update_OwnZoneScope_ReturnsBadRequest()
    {
        using HttpClient admin = await AdminAsync();
        JsonElement me = await admin.GetFromJsonAsync<JsonElement>("/api/users/me");
        using HttpResponseMessage response = await admin.PutAsJsonAsync(
            $"/api/users/{me.GetProperty("id").GetGuid()}",
            new
            {
                displayName = me.GetProperty("displayName").GetString(),
                email = me.GetProperty("email").GetString(),
                allowedZoneIds = Array.Empty<Guid>(),
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>A user administrator needs zone read permission to inspect zone grants or change them.</summary>
    [Fact]
    public async Task Update_AdministratorWithoutZoneRead_HidesGrantsAndRefusesScopeWrites()
    {
        using HttpClient admin = await AdminAsync();
        Guid zone = await ZoneAsync(admin);
        string operatorName = NewName();
        Guid operatorId = await NewUserAsync(admin, operatorName);
        foreach (string permission in new[] { "users:read", "users:write" })
            (
                await admin.PostAsJsonAsync(
                    $"/api/users/{operatorId}/permissions",
                    new { permission }
                )
            ).EnsureSuccessStatusCode();

        Guid target = await NewUserAsync(admin, NewName());
        (
            await admin.PutAsJsonAsync(
                $"/api/users/{target}",
                new { email = $"{NewName()}@example.test", allowedZoneIds = new[] { zone } }
            )
        ).EnsureSuccessStatusCode();
        using HttpClient account = await SignInAsync(operatorName, Password);
        Assert.Empty((await GrantsAsync(account, target)).EnumerateArray());
        (
            await account.PutAsJsonAsync(
                $"/api/users/{target}",
                new { email = $"{NewName()}@example.test", displayName = "profile edit" }
            )
        ).EnsureSuccessStatusCode();
        using HttpResponseMessage clear = await account.PutAsJsonAsync(
            $"/api/users/{target}",
            new { email = $"{NewName()}@example.test", allowedZoneIds = (Guid[])null }
        );
        Assert.Equal(HttpStatusCode.Forbidden, clear.StatusCode);
        using HttpResponseMessage assign = await account.PostAsJsonAsync(
            "/api/users",
            new
            {
                userName = NewName(),
                email = $"{NewName()}@example.test",
                password = Password,
                allowedZoneIds = new[] { zone },
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, assign.StatusCode);
        Assert.Equal(
            zone,
            Assert.Single((await GrantsAsync(admin, target)).EnumerateArray()).GetGuid()
        );
    }

    /// <summary>A zone-restricted reader can inspect an account without receiving its assigned zone IDs.</summary>
    [Fact]
    public async Task Get_ZoneRestrictedReader_HidesAnotherUsersGrantList()
    {
        using HttpClient admin = await AdminAsync();
        Guid zone = await ZoneAsync(admin);
        string readerName = NewName();
        Guid reader = await NewUserAsync(admin, readerName);
        foreach (string permission in new[] { "users:read", "zones:read" })
            (
                await admin.PostAsJsonAsync($"/api/users/{reader}/permissions", new { permission })
            ).EnsureSuccessStatusCode();
        (
            await admin.PutAsJsonAsync(
                $"/api/users/{reader}",
                new { email = $"{NewName()}@example.test", allowedZoneIds = Array.Empty<Guid>() }
            )
        ).EnsureSuccessStatusCode();

        string targetName = NewName();
        Guid target = await NewUserAsync(admin, targetName);
        (
            await admin.PutAsJsonAsync(
                $"/api/users/{target}",
                new { email = $"{NewName()}@example.test", allowedZoneIds = new[] { zone } }
            )
        ).EnsureSuccessStatusCode();
        using HttpClient account = await SignInAsync(readerName, Password);
        Assert.Empty((await GrantsAsync(account, target)).EnumerateArray());
    }
}
