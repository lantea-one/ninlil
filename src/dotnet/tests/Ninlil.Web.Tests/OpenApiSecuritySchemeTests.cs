using System.Text.Json.Nodes;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers the authentication schemes the served OpenAPI document declares
///     (<c>/swagger/v1/swagger.json</c>, fetched from the shared in-process host over real HTTP):
///     the <c>Bearer</c> JWT scheme and the <c>ApiToken</c> scheme, which Swagger UI's Authorize
///     dialog and generated clients read to learn how to send a credential.
/// </summary>
[Collection(WebTestCollection.Name)]
public class OpenApiSecuritySchemeTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>
    ///     This method fetches and parses the served document.
    /// </summary>
    private async Task<JsonNode> GetDocumentAsync()
    {
        string served = await factory.CreateClient().GetStringAsync("/swagger/v1/swagger.json");
        return JsonNode.Parse(served);
    }

    /// <summary>
    ///     Checks that the generated OpenAPI document describes the application JWT as HTTP bearer
    ///     authentication.
    /// </summary>
    [Fact]
    public async Task Document_Declares_TheBearerSchemeAsAnHttpBearerJwt()
    {
        JsonNode scheme = (await GetDocumentAsync())["components"]["securitySchemes"]["Bearer"];

        Assert.NotNull(scheme);
        Assert.Equal("http", scheme["type"].GetValue<string>());
        Assert.Equal("Bearer", scheme["scheme"].GetValue<string>());
    }

    /// <summary>
    ///     Checks that the generated document describes opaque API tokens as API keys carried in
    ///     the Authorization header.
    /// </summary>
    [Fact]
    public async Task Document_Declares_TheApiTokenSchemeAsAnApiKeyInTheAuthorizationHeader()
    {
        JsonNode scheme = (await GetDocumentAsync())["components"]["securitySchemes"]["ApiToken"];

        Assert.NotNull(scheme);
        Assert.Equal("apiKey", scheme["type"].GetValue<string>());
        Assert.Equal("header", scheme["in"].GetValue<string>());
        Assert.Equal("Authorization", scheme["name"].GetValue<string>());

        // Swagger UI sends the typed value as written, so the description has to tell the user
        // to include the prefix the handler requires.
        string description = scheme["description"].GetValue<string>();
        Assert.Contains("ApiToken", description);

        // Swagger UI renders descriptions as Markdown and sanitises HTML, so a placeholder in
        // angle brackets disappears from the Authorize dialog.
        Assert.DoesNotContain("<", description);
        Assert.DoesNotContain(">", description);
    }

    /// <summary>Permission policies and plain sign-in checks accept either admin credential.</summary>
    [Theory]
    [InlineData("/api/zones", "get")]
    [InlineData("/api/users/me/email", "post")]
    [InlineData("/api/auth/two-factor/status", "get")]
    public async Task Document_ProtectedOperation_OffersEitherCredential(string path, string method)
    {
        JsonNode document = await GetDocumentAsync();
        Assert.Null(document["security"]);
        JsonArray requirements = document["paths"][path][method]["security"].AsArray();
        Assert.Equal(2, requirements.Count);
        Assert.Equal(
            ["ApiToken", "Bearer"],
            requirements.Select(r => Assert.Single(r.AsObject()).Key).Order().ToArray()
        );
    }

    /// <summary>Public operations and TSIG-only peer calls must not request admin credentials.</summary>
    [Theory]
    [InlineData("/status", "get")]
    [InlineData("/documentation", "get")]
    [InlineData("/api/auth/login", "post")]
    [InlineData("/api/auth/refresh", "post")]
    [InlineData("/api/auth/forgot-password", "post")]
    [InlineData("/api/auth/sso", "get")]
    [InlineData("/api/cluster/channel/config-sync", "post")]
    public async Task Document_OperationWithoutAdminAuthentication_RequestsNoAdminCredentials(
        string path,
        string method
    )
    {
        JsonNode document = await GetDocumentAsync();
        Assert.Null(document["security"]);
        JsonNode operation = document["paths"][path][method];
        Assert.NotNull(operation);
        Assert.Null(operation["security"]);
    }
}
