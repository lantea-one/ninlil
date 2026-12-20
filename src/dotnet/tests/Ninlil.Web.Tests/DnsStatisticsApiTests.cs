using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Statistics;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Reads flushed DNS rollups through the shared host and its authenticated API.</summary>
[Collection(WebTestCollection.Name)]
public class DnsStatisticsApiTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>Queries, types and upstreams from answered events appear in their chart buckets.</summary>
    [Fact]
    public async Task DnsReads_WhenAnswersHaveFlushed_ShowTotalsTypesAndWeightedLatency()
    {
        Guid node = factory.Services.GetRequiredService<IStatisticsNodeIdentity>().NodeId;
        var subscriber = Assert.Single(
            factory.Services.GetServices<IDnsServerEventSubscriber<DnsQueryAnsweredEvent>>(),
            instance => instance.GetType().Assembly == typeof(StatisticsWriter).Assembly
        );
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string upstream = $"test.upstream-{Guid.NewGuid():N}";
        DnsQueryAnsweredEvent answer = new(
            now,
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            "stats.example.test.",
            DnsResourceRecordTypeEnum.MX,
            DnsResponseCodeEnum.NoError,
            1,
            AnswerSource: DnsAnswerSourceEnum.Forwarder,
            ElapsedMicroseconds: 500,
            Upstream: upstream
        );
        await subscriber.HandleAsync(answer, CancellationToken.None);
        await subscriber.HandleAsync(
            answer with
            {
                ElapsedMicroseconds = 1500,
            },
            CancellationToken.None
        );
        await factory.Services.GetRequiredService<StatisticsWriter>().FlushAsync();

        using HttpClient client = await CreateAuthenticatedClientAsync();
        string range = $"fromUtc={now.AddMinutes(-1):O}&toUtc={now.AddMinutes(1):O}".Replace(
            "+",
            "%2B",
            StringComparison.Ordinal
        );
        JsonElement summary = await client.GetFromJsonAsync<JsonElement>(
            $"/api/statistics/summary?{range}"
        );
        JsonElement local = await client.GetFromJsonAsync<JsonElement>(
            $"/api/statistics/summary?{range}&nodeId={node}"
        );
        Assert.True(summary.GetProperty("totalQueries").GetInt64() >= 2);
        Assert.Equal(
            summary.GetProperty("totalQueries").GetInt64(),
            local.GetProperty("totalQueries").GetInt64()
        );

        JsonElement nodes = await client.GetFromJsonAsync<JsonElement>(
            $"/api/statistics/nodes?{range}"
        );
        Assert.True(
            Assert
                .Single(nodes.EnumerateArray(), row => row.GetProperty("nodeId").GetGuid() == node)
                .GetProperty("isThisNode")
                .GetBoolean()
        );

        JsonElement mix = await client.GetFromJsonAsync<JsonElement>(
            $"/api/statistics/mix?{range}"
        );
        Assert.Contains(
            mix.GetProperty("queryTypes").EnumerateArray(),
            row =>
                row.GetProperty("key").GetString() == "MX"
                && row.GetProperty("count").GetInt64() >= 2
        );

        JsonElement upstreams = await client.GetFromJsonAsync<JsonElement>(
            $"/api/statistics/upstreams?{range}&bucket=Minute"
        );
        JsonElement result = Assert.Single(
            upstreams.EnumerateArray(),
            row => row.GetProperty("name").GetString() == upstream
        );
        Assert.Equal(2, result.GetProperty("count").GetInt64());
        Assert.Equal(1000, result.GetProperty("averageLatencyMicroseconds").GetDouble());
        Assert.Single(result.GetProperty("series").EnumerateArray());
    }

    /// <summary>Invalid ranges or bucket kinds return a request error.</summary>
    [Theory]
    [InlineData("2026-01-03T00:00:00Z", "2026-01-01T00:00:00Z", "Hour")]
    [InlineData("2026-01-01T00:00:00Z", "2026-01-04T00:00:00Z", "Minute")]
    [InlineData("2026-01-01T00:00:00Z", "2026-01-02T00:00:00Z", "9")]
    public async Task TimeSeries_WithInvalidRangeOrBucket_ReturnsBadRequest(
        string from,
        string to,
        string bucket
    )
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        using HttpResponseMessage response = await client.GetAsync(
            $"/api/statistics/timeseries?fromUtc={from}&toUtc={to}&bucket={bucket}"
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Query log permission also protects aggregated domain and client data.</summary>
    [Fact]
    public async Task Top_WithoutQueryLogPermission_IsForbidden()
    {
        using HttpClient client = await CreateUnprivilegedClientAsync();
        using HttpResponseMessage response = await client.GetAsync(
            "/api/statistics/top?fromUtc=2026-01-01T00:00:00Z&toUtc=2026-01-02T00:00:00Z&kind=Client"
        );
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Authenticate through the same route as the console.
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
        string userName = $"statistics-reader-{Guid.NewGuid():N}";
        const string password = "Dns-Cache-Test-Password-1234!";

        using HttpResponseMessage createResponse = await adminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                userName,
                password,
                $"{userName}@localhost.local",
                "Statistics Reader"
            )
        );
        createResponse.EnsureSuccessStatusCode();

        return await CreateAuthenticatedClientAsync(userName, password);
    }
}
