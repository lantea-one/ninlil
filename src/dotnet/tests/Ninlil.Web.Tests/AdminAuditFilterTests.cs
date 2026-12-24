using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Web.History;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises audit collection through the shared HTTP host and reads the stored entries to
///     verify successful management actions never persist sensitive request or response data.
/// </summary>
[Collection(WebTestCollection.Name)]
public class AdminAuditFilterTests(NinlilDnsWebApplicationFactory factory)
{
    private const string CredentialsPath = "/api/cloud-provider-credentials";
    private const string TokensPath = "/api/api-tokens";

    /// <summary>
    ///     A token-authenticated update attributes the operation to its user. A failed update
    ///     and a read-only POST produce no audit entry.
    /// </summary>
    [Fact]
    public async Task Audit_AdminMutationWithApiToken_RecordsSafeMetadataAndIgnoresFailedAndReadOnlyRequests()
    {
        using HttpClient admin = factory.CreateClient();
        using HttpResponseMessage loginResponse = await admin.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );
        loginResponse.EnsureSuccessStatusCode();
        LoginResponse login = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );
        Guid actorId = Guid.Parse(
            new JwtSecurityTokenHandler().ReadJwtToken(login.AccessToken).Subject
        );

        string name = $"audit-{Guid.NewGuid():N}";
        string secret = $"credential-{Guid.NewGuid():N}";
        string query = $"query-{Guid.NewGuid():N}";
        DateTimeOffset from = DateTimeOffset.UtcNow;
        using HttpResponseMessage create = await admin.PostAsJsonAsync(
            CredentialsPath,
            new
            {
                name,
                providerType = "Cloudflare",
                credentials = new Dictionary<string, string> { ["ApiToken"] = secret },
            }
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        CloudProviderCredentialCreateResponse created =
            await create.Content.ReadFromJsonAsync<CloudProviderCredentialCreateResponse>();
        string path = $"{CredentialsPath}/{created.Credential.Id}";

        Guid tokenId = Guid.Empty;
        try
        {
            using HttpResponseMessage issue = await admin.PostAsJsonAsync(
                TokensPath,
                new { name, oneTime = false }
            );
            issue.EnsureSuccessStatusCode();
            CreateApiTokenResponse issued =
                await issue.Content.ReadFromJsonAsync<CreateApiTokenResponse>();
            string rawToken = issued.RawToken;
            tokenId = issued.Token.Id;
            using HttpClient tokenClient = factory.CreateClient();
            tokenClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "ApiToken",
                rawToken
            );

            using HttpResponseMessage lookup = await admin.PostAsJsonAsync(
                "/api/filter-check",
                new { domain = $"{name}.test" }
            );
            lookup.EnsureSuccessStatusCode();
            using HttpResponseMessage failed = await tokenClient.PutAsJsonAsync(
                path,
                new { name, providerType = "Cloudflare" }
            );
            Assert.Equal(HttpStatusCode.BadRequest, failed.StatusCode);
            using HttpResponseMessage replace = await tokenClient.PutAsJsonAsync(
                $"{path}?unused={query}",
                new
                {
                    name,
                    providerType = "Cloudflare",
                    credentials = new Dictionary<string, string> { ["ApiToken"] = secret },
                }
            );
            Assert.Equal(HttpStatusCode.NoContent, replace.StatusCode);

            IReadOnlyList<LogEntity> rows = await WaitForReplacementAsync(
                from,
                created.Credential.Id
            );
            LogEntity row = Assert.Single(
                rows,
                entry =>
                    entry.Message == "CloudProviderCredentials.Replace"
                    && ReadMetadata(entry).TargetId == created.Credential.Id
            );
            Assert.Equal(HistoryBuffer.AuditCategory, row.Category);
            Assert.Equal(
                new AuditMetadata(
                    actorId,
                    created.Credential.Id,
                    "PUT",
                    (int)HttpStatusCode.NoContent
                ),
                ReadMetadata(row)
            );
            Assert.DoesNotContain(rows, entry => entry.Message == "FilterCheck.Check");
            Assert.Contains(
                rows,
                entry =>
                    entry.Message == "ApiTokens.Create" && ReadMetadata(entry).ActorId == actorId
            );

            string persisted = JsonSerializer.Serialize(rows);
            foreach (string value in new[] { name, secret, rawToken, query })
                Assert.DoesNotContain(value, persisted, StringComparison.Ordinal);
        }
        finally
        {
            using HttpResponseMessage cleanup = await admin.DeleteAsync(path);
            if (tokenId != Guid.Empty)
            {
                using HttpResponseMessage revoke = await admin.DeleteAsync(
                    $"{TokensPath}/{tokenId}"
                );
            }
        }
    }

    private async Task<IReadOnlyList<LogEntity>> WaitForReplacementAsync(
        DateTimeOffset from,
        Guid targetId
    )
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        IReadOnlyList<LogEntity> rows = [];
        do
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ILogRepository logs = scope.ServiceProvider.GetRequiredService<ILogRepository>();
            rows = await logs.SearchAsync(
                from,
                DateTimeOffset.UtcNow,
                LogSeverityEnum.Trace,
                HistoryBuffer.AuditCategory,
                0,
                100
            );
            if (
                rows.Any(entry =>
                    entry.Message == "CloudProviderCredentials.Replace"
                    && ReadMetadata(entry).TargetId == targetId
                )
            )
                return rows;

            await Task.Delay(100);
        } while (DateTimeOffset.UtcNow < deadline);

        return rows;
    }

    private static AuditMetadata ReadMetadata(LogEntity entry) =>
        JsonSerializer.Deserialize<AuditMetadata>(entry.PropertiesJson);
}
