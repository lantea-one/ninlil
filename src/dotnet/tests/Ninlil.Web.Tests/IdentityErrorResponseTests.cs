using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class checks the error responses of <see cref="Controllers.UsersController" />,
///     <see cref="Controllers.RolesController" />, <see cref="Controllers.ApiTokensController" />
///     and <see cref="Controllers.TwoFactorController" /> over HTTP on the shared in-process host,
///     signed in as the bootstrap administrator (or a new user for the two-factor case). Each
///     response must be an RFC 7807 <c>application/problem+json</c> body written by
///     <see cref="Ninlil.Web.ExceptionHandling.NinlilExceptionHandler" />, with the Identity error
///     codes as field errors where Identity reports them.
///     <see cref="AdministrativeErrorResponseTests" /> does the same for the other controllers.
/// </summary>
[Collection(WebTestCollection.Name)]
public class IdentityErrorResponseTests(NinlilDnsWebApplicationFactory factory)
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

    /// <summary>
    ///     Returns problem JSON with the missing user identifier and its entity type.
    /// </summary>
    [Fact]
    public async Task GetUser_ForANonExistentId_Returns404WithNotFoundProblemDetails()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        Guid missingUserId = Guid.NewGuid();

        HttpResponseMessage response = await client.GetAsync($"/api/users/{missingUserId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        JsonElement body = await ParseBodyAsync(response);
        Assert.Equal(404, body.GetProperty("status").GetInt32());
        Assert.Equal("User", body.GetProperty("entityType").GetString());
        Assert.Equal(missingUserId.ToString(), body.GetProperty("entityId").GetString());
    }

    /// <summary>
    ///     Identifies the missing role and its key in the not-found problem response.
    /// </summary>
    [Fact]
    public async Task GetRole_ForANonExistentId_Returns404WithNotFoundProblemDetails()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        Guid missingRoleId = Guid.NewGuid();

        HttpResponseMessage response = await client.GetAsync($"/api/roles/{missingRoleId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        JsonElement body = await ParseBodyAsync(response);
        Assert.Equal("Role", body.GetProperty("entityType").GetString());
        Assert.Equal(missingRoleId.ToString(), body.GetProperty("entityId").GetString());
    }

    /// <summary>
    ///     Returns a not-found problem that names the missing token resource and identifier.
    /// </summary>
    [Fact]
    public async Task RevokeApiToken_ForANonExistentId_Returns404WithNotFoundProblemDetails()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        Guid missingTokenId = Guid.NewGuid();

        HttpResponseMessage response = await client.DeleteAsync(
            $"/api/api-tokens/{missingTokenId}"
        );

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);

        JsonElement body = await ParseBodyAsync(response);
        Assert.Equal("ApiToken", body.GetProperty("entityType").GetString());
        Assert.Equal(missingTokenId.ToString(), body.GetProperty("entityId").GetString());
    }

    /// <summary>
    ///     Places the duplicate username failure in the structured validation errors.
    /// </summary>
    [Fact]
    public async Task CreateUser_WithAnAlreadyTakenUserName_Returns400WithFieldErrors()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string userName = $"duplicate-user-{Guid.NewGuid():N}";

        HttpResponseMessage firstResponse = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                userName,
                "Test-Password-5678!",
                $"{userName}@localhost.local",
                "First Copy"
            )
        );
        firstResponse.EnsureSuccessStatusCode();

        HttpResponseMessage duplicateResponse = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                userName,
                "Test-Password-5678!",
                $"{userName}-2@localhost.local",
                "Second Copy"
            )
        );

        Assert.Equal(HttpStatusCode.BadRequest, duplicateResponse.StatusCode);
        Assert.Equal(
            "application/problem+json",
            duplicateResponse.Content.Headers.ContentType?.MediaType
        );

        JsonElement body = await ParseBodyAsync(duplicateResponse);
        Assert.Equal(
            "One or more validation errors occurred.",
            body.GetProperty("title").GetString()
        );
        JsonElement errors = body.GetProperty("errors");
        Assert.True(
            errors.TryGetProperty("DuplicateUserName", out JsonElement duplicateUserNameErrors)
        );
        Assert.True(duplicateUserNameErrors.GetArrayLength() > 0);
    }

    /// <summary>Places a duplicate role name in the expected validation error member.</summary>
    [Fact]
    public async Task CreateRole_WithAnAlreadyTakenName_Returns400WithFieldErrors()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();
        string roleName = $"duplicate-role-{Guid.NewGuid():N}";

        HttpResponseMessage firstResponse = await client.PostAsJsonAsync(
            "/api/roles",
            new CreateRoleRequest(roleName, "First copy of this role.")
        );
        firstResponse.EnsureSuccessStatusCode();

        HttpResponseMessage duplicateResponse = await client.PostAsJsonAsync(
            "/api/roles",
            new CreateRoleRequest(roleName, "Second copy of this role.")
        );

        Assert.Equal(HttpStatusCode.BadRequest, duplicateResponse.StatusCode);

        JsonElement body = await ParseBodyAsync(duplicateResponse);
        JsonElement errors = body.GetProperty("errors");
        Assert.True(
            errors.TryGetProperty("DuplicateRoleName", out JsonElement duplicateRoleNameErrors)
        );
        Assert.True(duplicateRoleNameErrors.GetArrayLength() > 0);
    }

    /// <summary>
    ///     Reports a single validation message for invalid authenticator enrollment without adding
    ///     a field-error dictionary.
    /// </summary>
    [Fact]
    public async Task EnableAuthenticator_WithAnInvalidCode_Returns400WithASingleMessageAndNoErrorsDictionary()
    {
        // A new user rather than the bootstrap administrator, as in IdentityAdminEndpointTests.
        HttpClient adminClient = await CreateAuthenticatedClientAsync();
        string userName = $"bad-totp-code-user-{Guid.NewGuid():N}";
        const string password = "Bad-Totp-Code-Test-1234!";

        HttpResponseMessage createResponse = await adminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                userName,
                password,
                $"{userName}@localhost.local",
                "Bad TOTP Code"
            )
        );
        createResponse.EnsureSuccessStatusCode();

        HttpClient userClient = factory.CreateClient();
        HttpResponseMessage loginResponse = await userClient.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(userName, password)
        );
        loginResponse.EnsureSuccessStatusCode();
        LoginResponse login = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        userClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );

        HttpResponseMessage setupResponse = await userClient.PostAsync(
            "/api/auth/two-factor/authenticator/setup",
            null
        );
        setupResponse.EnsureSuccessStatusCode();

        HttpResponseMessage enableResponse = await userClient.PostAsJsonAsync(
            "/api/auth/two-factor/authenticator/enable",
            new TwoFactorCodeRequest("000000")
        );

        Assert.Equal(HttpStatusCode.BadRequest, enableResponse.StatusCode);

        JsonElement body = await ParseBodyAsync(enableResponse);
        Assert.Equal(
            "The provided authenticator code is not valid.",
            body.GetProperty("detail").GetString()
        );
        Assert.False(body.TryGetProperty("errors", out _));
    }

    private static async Task<JsonElement> ParseBodyAsync(HttpResponseMessage response)
    {
        string content = await response.Content.ReadAsStringAsync();

        return JsonDocument.Parse(content).RootElement.Clone();
    }
}
