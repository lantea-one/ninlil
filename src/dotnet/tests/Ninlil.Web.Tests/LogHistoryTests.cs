using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Web.History;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises the two log histories over HTTP on the shared host. A private time window
///     keeps seeded legacy rows separate from live requests and server events.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class LogHistoryTests(NinlilDnsWebApplicationFactory factory)
{
    private async Task<HttpClient> SignInAsync(string userName, string password)
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(userName, password)
        );
        loginResponse.EnsureSuccessStatusCode();
        LoginResponse login = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );

        return client;
    }

    private Task<HttpClient> SignInAsAdminAsync() =>
        SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );

    /// <summary>
    ///     This method creates a user as the administrator, grants it exactly one direct
    ///     permission and returns a client signed in as it (after the grant, so the access token
    ///     carries the permission), with its identifier.
    /// </summary>
    private async Task<(HttpClient Client, Guid Id)> CreateUserWithPermissionAsync(
        string permission
    )
    {
        using HttpClient admin = await SignInAsAdminAsync();
        string userName = $"log-reader-{Guid.NewGuid():N}";
        const string password = "Grant-Test-Password-1234!";

        HttpResponseMessage createResponse = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(userName, password, $"{userName}@localhost.local", "Grant Test")
        );
        createResponse.EnsureSuccessStatusCode();
        UserSummary created = await createResponse.Content.ReadFromJsonAsync<UserSummary>();

        HttpResponseMessage grantResponse = await admin.PostAsJsonAsync(
            $"/api/users/{created.Id}/permissions",
            new UserPermissionRequest(permission)
        );
        Assert.Equal(HttpStatusCode.NoContent, grantResponse.StatusCode);

        return (await SignInAsync(userName, password), created.Id);
    }

    /// <summary>Each grant permits one history. DNS query access grants neither.</summary>
    [Theory]
    [InlineData("auditlog:read", HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData("serverlog:read", HttpStatusCode.Forbidden, HttpStatusCode.OK)]
    [InlineData("querylog:read", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    public async Task Search_SinglePermission_SeparatesHistories(
        string permission,
        HttpStatusCode audit,
        HttpStatusCode server
    )
    {
        (HttpClient client, _) = await CreateUserWithPermissionAsync(permission);
        using (client)
        {
            Assert.Equal(audit, (await client.GetAsync("/api/logs/audit")).StatusCode);
            Assert.Equal(server, (await client.GetAsync("/api/logs/server")).StatusCode);
        }
    }

    /// <summary>Both history routes require authentication.</summary>
    [Theory]
    [InlineData("server")]
    [InlineData("audit")]
    public async Task Search_AnonymousCaller_RequiresAuthentication(string stream)
    {
        using HttpClient client = factory.CreateClient();
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/logs/" + stream)).StatusCode
        );
    }

    /// <summary>Unbounded windows and undefined levels are refused before storage.</summary>
    [Theory]
    [InlineData("fromUtc=2025-02-01&toUtc=2025-01-01")]
    [InlineData("fromUtc=2025-01-01&toUtc=2025-04-01")]
    [InlineData("minimumSeverity=9")]
    public async Task Search_InvalidFilter_ReturnsBadRequest(string filter)
    {
        using HttpClient client = await SignInAsAdminAsync();
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await client.GetAsync("/api/logs/server?" + filter)).StatusCode
        );
    }

    /// <summary>Only recognized metadata reaches readers, even for corrupt or unrelated rows.</summary>
    [Fact]
    public async Task Search_MixedLogRows_ReturnsOnlySafeFieldsAndFilteredTotals()
    {
        using HttpClient client = await SignInAsAdminAsync();
        DateTimeOffset time = DateTimeOffset.UtcNow.AddDays(-5);
        const string marker = "unsafe-value-in-history";
        LogEntity Row(string category, string message, LogSeverityEnum severity) =>
            new()
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = time,
                TimestampUtc = time,
                Category = category,
                Message = message,
                Exception = marker,
                PropertiesJson = marker,
                Severity = severity,
            };
        LogEntity first = Row(HistoryBuffer.ServerCategory, "DnsWarning", LogSeverityEnum.Warning);
        LogEntity second = Row(HistoryBuffer.ServerCategory, marker, LogSeverityEnum.Error);
        LogEntity audit = Row(
            HistoryBuffer.AuditCategory,
            "Roles.Create",
            LogSeverityEnum.Information
        );
        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            await scope
                .ServiceProvider.GetRequiredService<ILogRepository>()
                .AddRangeAsync([
                    first,
                    second,
                    audit,
                    Row("Other", marker, LogSeverityEnum.Error),
                    Row(HistoryBuffer.ServerCategory, "HostStarted", LogSeverityEnum.Information),
                ]);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        string stamp = Uri.EscapeDataString(time.ToString("O"));
        string range = $"?fromUtc={stamp}&toUtc={stamp}";
        string url = "/api/logs/server" + range + "&minimumSeverity=Warning&take=1";
        PagedResult<LogEntryDetail> page = await client.GetFromJsonAsync<
            PagedResult<LogEntryDetail>
        >(url);
        Assert.Equal(2, page.TotalCount);
        LogEntryDetail a = Assert.Single(page.Items);
        LogEntryDetail b = Assert.Single(
            (await client.GetFromJsonAsync<PagedResult<LogEntryDetail>>(url + "&skip=1")).Items
        );
        Assert.True(new HashSet<Guid> { a.Id, b.Id }.SetEquals([first.Id, second.Id]));
        Assert.Contains("DNS warning", new[] { a, b }.Single(x => x.Id == first.Id).Message);
        foreach (string path in new[] { "/api/logs/server", "/api/logs/audit" })
            Assert.DoesNotContain(marker, await client.GetStringAsync(path + range));
        PagedResult<LogEntryDetail> history = await client.GetFromJsonAsync<
            PagedResult<LogEntryDetail>
        >("/api/logs/audit" + range);
        LogEntryDetail item = Assert.Single(history.Items);
        Assert.Equal(audit.Id, item.Id);
        Assert.Null(item.ActorId);
    }

    /// <summary>A server event storm cannot displace the next administrative operation.</summary>
    [Fact]
    public void Buffer_ServerQueueFull_KeepsAuditCapacityAndReportsLoss()
    {
        HistoryBuffer buffer = new();
        for (int i = 0; i < 1026; i++)
            buffer.Server(ServerEvent.WebWarning);
        buffer.Audit("Roles.Create", Guid.NewGuid(), null, "POST", 201);
        Assert.True(buffer.TryReadAudit(out LogEntity entry));
        Assert.Equal("Roles.Create", entry.Message);
        Assert.Equal(2, buffer.TakeDroppedCount());
        Assert.Equal(0, buffer.TakeDroppedCount());
    }
}
