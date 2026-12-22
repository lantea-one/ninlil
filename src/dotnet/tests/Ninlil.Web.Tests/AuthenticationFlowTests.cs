using System.Net;
using System.Net.Http.Json;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers sign-in over HTTP on the shared in-process host: password login as the
///     bootstrap administrator, a wrong password, requests with and without a bearer token,
///     refresh-token rotation, and authenticator (TOTP) enrollment followed by a two-step login,
///     with <see cref="TotpGenerator" /> playing the authenticator app.
/// </summary>
[Collection(WebTestCollection.Name)]
public class AuthenticationFlowTests(NinlilDnsWebApplicationFactory factory)
{
    private HttpClient CreateClient() => factory.CreateClient();

    private async Task<LoginResponse> LoginAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );

        response.EnsureSuccessStatusCode();

        return await response.Content.ReadFromJsonAsync<LoginResponse>();
    }

    /// <summary>
    ///     Uses the test host's bootstrap account to obtain nonempty access and refresh tokens
    ///     without a two-factor challenge.
    /// </summary>
    [Fact]
    public async Task LoginWithTheBootstrapAdministratorCredentialsSucceedsAndReturnsTokens()
    {
        HttpClient client = CreateClient();

        LoginResponse login = await LoginAsync(client);

        Assert.False(login.RequiresTwoFactor);
        Assert.False(string.IsNullOrWhiteSpace(login.AccessToken));
        Assert.False(string.IsNullOrWhiteSpace(login.RefreshToken));
        Assert.NotNull(login.ExpiresAtUtc);
    }

    /// <summary>Rejects bootstrap login when the submitted password is incorrect.</summary>
    [Fact]
    public async Task LoginWithTheWrongPasswordFails()
    {
        HttpClient client = CreateClient();

        HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(NinlilDnsWebApplicationFactory.AdminUserName, "not the password")
        );

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Keeps endpoint data behind authentication when credentials are absent.</summary>
    [Fact]
    public async Task ProtectedEndpointWithoutATokenReturnsUnauthorized()
    {
        HttpClient client = CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/users");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    ///     Allows an authenticated request to an endpoint that has no additional permission
    ///     requirement.
    /// </summary>
    [Fact]
    public async Task ProtectedEndpointRequiringOnlyAuthenticationSucceedsWithAValidToken()
    {
        // The JWT bearer handler must keep MapInboundClaims off. Its default mapping renames
        // "sub" to ClaimTypes.NameIdentifier, and then every [Authorize]-only endpoint that reads
        // the user's "sub" claim, such as /api/api-tokens, returns 401 for a valid token.
        // [RequirePermission] endpoints read claims differently and keep working, so only an
        // endpoint like this one shows the problem.
        HttpClient client = CreateClient();

        LoginResponse login = await LoginAsync(client);
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", login.AccessToken);

        HttpResponseMessage response = await client.GetAsync("/api/api-tokens");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    ///     Confirms the bootstrap wildcard satisfies the endpoint's explicit permission check.
    /// </summary>
    [Fact]
    public async Task PermissionGatedEndpointSucceedsForTheBootstrapAdministratorsWildcardPermission()
    {
        HttpClient client = CreateClient();

        LoginResponse login = await LoginAsync(client);
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", login.AccessToken);

        // The shared host holds every user the other tests create, so ask for the largest page
        // to keep the administrator on it.
        HttpResponseMessage response = await client.GetAsync(
            $"/api/users?take={PaginationQuery.MaxTake}"
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        PagedResult<UserSummary> users = await response.Content.ReadFromJsonAsync<
            PagedResult<UserSummary>
        >();
        Assert.Contains(
            users.Items,
            user => user.UserName == NinlilDnsWebApplicationFactory.AdminUserName
        );
    }

    /// <summary>
    ///     Issues a new token pair and rejects reuse of the refresh token from the earlier session
    ///     state.
    /// </summary>
    [Fact]
    public async Task RefreshRotatesTheTokenAndTheOldRefreshTokenCanNoLongerBeUsed()
    {
        HttpClient client = CreateClient();

        LoginResponse login = await LoginAsync(client);

        HttpResponseMessage refreshResponse = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(login.RefreshToken)
        );
        refreshResponse.EnsureSuccessStatusCode();

        AuthenticationResult refreshed =
            await refreshResponse.Content.ReadFromJsonAsync<AuthenticationResult>();
        Assert.NotEqual(login.RefreshToken, refreshed.RefreshToken);
        Assert.NotEqual(login.AccessToken, refreshed.AccessToken);

        HttpResponseMessage reuseResponse = await client.PostAsJsonAsync(
            "/api/auth/refresh",
            new RefreshRequest(login.RefreshToken)
        );
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResponse.StatusCode);
    }

    /// <summary>
    ///     Enables the authenticator and verifies that a subsequent login completes only after the
    ///     two-factor challenge.
    /// </summary>
    [Fact]
    public async Task TwoFactorEnrollmentAndLoginFlowWorksEndToEnd()
    {
        // A separate account, so enabling two-factor here never affects the bootstrap
        // administrator that other tests sign in as.
        HttpClient client = CreateClient();
        LoginResponse adminLogin = await LoginAsync(client);
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", adminLogin.AccessToken);

        const string userName = "totp-test-user";
        const string password = "Totp-Test-Password-1234!";

        HttpResponseMessage createResponse = await client.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                userName,
                password,
                "totp-test-user@localhost.local",
                "TOTP Test User"
            )
        );
        createResponse.EnsureSuccessStatusCode();

        client.DefaultRequestHeaders.Authorization = null;

        HttpClient userClient = CreateClient();
        HttpResponseMessage userLoginResponse = await userClient.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(userName, password)
        );
        userLoginResponse.EnsureSuccessStatusCode();
        LoginResponse userLogin =
            await userLoginResponse.Content.ReadFromJsonAsync<LoginResponse>();

        userClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", userLogin.AccessToken);

        HttpResponseMessage setupResponse = await userClient.PostAsync(
            "/api/auth/two-factor/authenticator/setup",
            null
        );
        setupResponse.EnsureSuccessStatusCode();
        AuthenticatorSetupResult setup =
            await setupResponse.Content.ReadFromJsonAsync<AuthenticatorSetupResult>();

        HttpResponseMessage enableResponse = await userClient.PostAsJsonAsync(
            "/api/auth/two-factor/authenticator/enable",
            new TwoFactorCodeRequest(TotpGenerator.GenerateCode(setup.SharedKey))
        );
        Assert.Equal(HttpStatusCode.NoContent, enableResponse.StatusCode);

        // A plain login must now report that a second factor is required, and must not itself
        // hand back usable tokens.
        HttpResponseMessage secondLoginResponse = await userClient.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(userName, password)
        );
        secondLoginResponse.EnsureSuccessStatusCode();
        LoginResponse secondLogin =
            await secondLoginResponse.Content.ReadFromJsonAsync<LoginResponse>();

        Assert.True(secondLogin.RequiresTwoFactor);
        Assert.False(string.IsNullOrWhiteSpace(secondLogin.MfaToken));
        Assert.Null(secondLogin.AccessToken);

        HttpResponseMessage twoFactorLoginResponse = await userClient.PostAsJsonAsync(
            "/api/auth/login/two-factor",
            new TwoFactorLoginRequest(
                secondLogin.MfaToken,
                TotpGenerator.GenerateCode(setup.SharedKey),
                "Authenticator"
            )
        );
        twoFactorLoginResponse.EnsureSuccessStatusCode();
        LoginResponse finalLogin =
            await twoFactorLoginResponse.Content.ReadFromJsonAsync<LoginResponse>();

        Assert.False(finalLogin.RequiresTwoFactor);
        Assert.False(string.IsNullOrWhiteSpace(finalLogin.AccessToken));
    }
}
