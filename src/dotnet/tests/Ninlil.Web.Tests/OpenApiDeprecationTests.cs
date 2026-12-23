using System.Text.Json.Nodes;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     These tests check the published identity settings contract through the shared HTTP host.
/// </summary>
[Collection(WebTestCollection.Name)]
public class OpenApiDeprecationTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>
    ///     Lockout fields are absent from the schema and both endpoint examples.
    /// </summary>
    [Theory]
    [InlineData("defaultLockoutTimeSpan")]
    [InlineData("maxFailedAccessAttempts")]
    [InlineData("allowedForNewUsers")]
    public async Task Document_IdentitySettingsLockoutProperty_IsAbsent(string propertyName)
    {
        string served = await factory.CreateClient().GetStringAsync("/swagger/v1/swagger.json");
        JsonNode document = JsonNode.Parse(served);

        JsonObject properties = document["components"]
            ["schemas"]["IdentitySettingsDetail"]["properties"]
            .AsObject();
        Assert.False(properties.ContainsKey(propertyName));
        JsonNode endpoint = document["paths"]["/api/identity-settings"];
        Assert.DoesNotContain(propertyName, endpoint.ToJsonString());
    }

    /// <summary>
    ///     Password configuration remains in the schema without a deprecation marker.
    /// </summary>
    [Fact]
    public async Task Document_IdentitySettingsPasswordProperty_IsNotDeprecated()
    {
        string served = await factory.CreateClient().GetStringAsync("/swagger/v1/swagger.json");
        JsonNode document = JsonNode.Parse(served);

        JsonNode property = document["components"]["schemas"]["IdentitySettingsDetail"][
            "properties"
        ]["requiredLength"];

        Assert.NotNull(property);
        Assert.Null(property["deprecated"]);
    }
}
