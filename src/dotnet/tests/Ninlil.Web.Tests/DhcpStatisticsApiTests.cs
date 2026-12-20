using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dhcp.Common.Statistics;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dhcp.Protocol.Dhcpv4;
using Ninlil.Dhcp.Server.Relay;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Statistics;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Exercises DHCP mode and statistics reads on the shared host and temporary DHCP hosts.</summary>
[Collection(WebTestCollection.Name)]
public class DhcpStatisticsApiTests(NinlilDnsWebApplicationFactory factory)
{
    private const string SummaryRoute = "/api/statistics/dhcp/summary";
    private const string SeriesRoute = "/api/statistics/dhcp/timeseries";

    /// <summary>The shared host starts with both DHCP engines Off.</summary>
    [Fact]
    public async Task Summary_WhenDhcpIsOff_ReturnsOffAndNoScopes()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync(factory);
        JsonElement summary = await client.GetFromJsonAsync<JsonElement>(SummaryRoute);
        Assert.Equal("Off", summary.GetProperty("dhcpv4Mode").GetString());
        Assert.Equal("Off", summary.GetProperty("dhcpv6Mode").GetString());
        Assert.Empty(summary.GetProperty("scopes").EnumerateArray());
    }

    /// <summary>Overlapping leases and reservations contribute only once to occupied percentages.</summary>
    [Fact]
    public async Task Summary_WhenV4IsLocal_ReportsScopeUtilization()
    {
        using WebApplicationFactory<Program> host = StartDhcpHost(relay: false);
        using HttpClient client = await CreateAuthenticatedClientAsync(host);
        using IServiceScope scope = host.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IDhcpScopeRepository>();
        var work = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        DhcpScopeEntity localPool = new()
        {
            Id = Guid.NewGuid(),
            Name = $"statistics-pool-{Guid.NewGuid():N}",
            ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            RangeStartAddress = "192.0.2.11",
            RangeEndAddress = "192.0.2.20",
            SubnetPrefixLength = 24,
            IsDisabled = true,
        };
        await repository.AddAsync(localPool);
        var leases = scope.ServiceProvider.GetRequiredService<ILeaseRepository>();
        var reservations = scope.ServiceProvider.GetRequiredService<IDhcpReservationRepository>();
        foreach (
            (string address, LeaseStateEnum state) in new[]
            {
                ("192.0.2.11", LeaseStateEnum.Active),
                ("192.0.2.12", LeaseStateEnum.Offered),
                // A quarantined lease has expired state and a future deadline.
                ("192.0.2.13", LeaseStateEnum.Expired),
            }
        )
        {
            await leases.AddAsync(
                new LeaseEntity
                {
                    Id = Guid.NewGuid(),
                    ScopeId = localPool.Id,
                    ScopeName = localPool.Name,
                    ProtocolVersion = InternetProtocolVersionEnum.IPv4,
                    IpAddress = address,
                    ClientIdentifier =
                        state == LeaseStateEnum.Expired
                            ? $"declined:{address}"
                            : $"stats-{Guid.NewGuid():N}",
                    State = state,
                    LeaseObtainedAtUtc = DateTimeOffset.UtcNow,
                    LeaseExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
                }
            );
        }

        foreach (string address in new[] { "192.0.2.11", "192.0.2.14", "192.0.2.99" })
        {
            await reservations.AddAsync(
                new DhcpReservationEntity
                {
                    Id = Guid.NewGuid(),
                    ScopeId = localPool.Id,
                    IpAddress = address,
                    ClientIdentifier = $"stats-{Guid.NewGuid():N}",
                }
            );
        }
        await work.SaveChangesAsync();

        JsonElement summary = await client.GetFromJsonAsync<JsonElement>(SummaryRoute);
        Assert.Equal("Local", summary.GetProperty("dhcpv4Mode").GetString());
        JsonElement detail = Assert.Single(
            summary.GetProperty("scopes").EnumerateArray(),
            item => item.GetProperty("scopeId").GetGuid() == localPool.Id
        );
        Assert.Equal("10", detail.GetProperty("totalSlots").GetString());
        Assert.Equal("6", detail.GetProperty("availableSlots").GetString());
        Assert.Equal(1, detail.GetProperty("leasedCount").GetInt32());
        Assert.Equal(1, detail.GetProperty("offeredCount").GetInt32());
        Assert.Equal(3, detail.GetProperty("reservedCount").GetInt32());
        Assert.Equal(40, detail.GetProperty("utilizationPercent").GetDouble());
        foreach (
            string field in new[]
            {
                "leasedPercent",
                "offeredPercent",
                "reservedPercent",
                "otherOccupiedPercent",
            }
        )
        {
            Assert.True(detail.TryGetProperty(field, out JsonElement value), $"Missing {field}");
            Assert.Equal(10, value.GetDouble());
        }
    }

    /// <summary>The relay shows forwarded and discarded counts and lists no local pools.</summary>
    [Fact]
    public async Task TimeSeries_WhenV4Relays_ReportsTrafficAndNoLocalPools()
    {
        using WebApplicationFactory<Program> host = StartDhcpHost(relay: true);
        using HttpClient client = await CreateAuthenticatedClientAsync(host);
        JsonElement summary = await client.GetFromJsonAsync<JsonElement>(SummaryRoute);
        Assert.Equal("Relay", summary.GetProperty("dhcpv4Mode").GetString());
        Assert.Empty(summary.GetProperty("scopes").EnumerateArray());

        var counters = host.Services.GetRequiredService<IDhcpMessageCounters>();
        counters.RecordV4Relay(DhcpRelayCountEnum.RequestForwarded);
        counters.RecordV4Relay(DhcpRelayCountEnum.ReplyForwarded);
        counters.RecordV4Relay(DhcpRelayCountEnum.Dropped);
        await host.Services.GetRequiredService<StatisticsWriter>().FlushAsync();
        Guid nodeId = host.Services.GetRequiredService<IStatisticsNodeIdentity>().NodeId;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string range = $"fromUtc={now.AddMinutes(-1):O}&toUtc={now.AddMinutes(1):O}".Replace(
            "+",
            "%2B",
            StringComparison.Ordinal
        );
        JsonElement rows = await client.GetFromJsonAsync<JsonElement>(
            $"{SeriesRoute}?protocol=IPv4&bucket=Minute&nodeId={nodeId}&{range}"
        );
        Assert.Contains(
            rows.EnumerateArray(),
            row =>
                row.GetProperty("relayRequestsForwarded").GetInt64() >= 1
                && row.GetProperty("relayRepliesForwarded").GetInt64() >= 1
                && row.GetProperty("relayDropped").GetInt64() >= 1
        );
    }

    /// <summary>Nodes share a lease table, so only their message counts are additive.</summary>
    [Fact]
    public async Task TimeSeries_AcrossNodes_SumsTrafficAndTakesTheLargestLeaseSample()
    {
        using WebApplicationFactory<Program> host = StartDhcpHost(relay: true);
        using HttpClient client = await CreateAuthenticatedClientAsync(host);
        await using AsyncServiceScope scope = host.Services.CreateAsyncScope();
        IMetricRepository metrics = scope.ServiceProvider.GetRequiredService<IMetricRepository>();
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        DateTimeOffset start = new(2030, 1, 2, 3, 0, 0, TimeSpan.Zero);
        await metrics.AddAsync([
            new(first, "dhcp-v4", "received.DISCOVER", 3600, start, 2),
            new(second, "dhcp-v4", "received.DISCOVER", 3600, start, 3),
            new(first, "dhcp-v4", "sent.OFFER", 3600, start, 1),
            new(second, "dhcp-v4", "relay.request.forwarded", 3600, start, 4),
        ]);
        await metrics.SetAsync([
            new(first, "dhcp-v4", "leases.active", 3600, start, 6),
            new(second, "dhcp-v4", "leases.active", 3600, start, 5),
        ]);

        JsonElement rows = await client.GetFromJsonAsync<JsonElement>(
            $"{SeriesRoute}?protocol=IPv4&bucket=Hour&fromUtc=2030-01-02T03:00:00Z&toUtc=2030-01-02T04:00:00Z"
        );
        JsonElement row = Assert.Single(rows.EnumerateArray());
        Assert.Equal(5, row.GetProperty("received")[0].GetProperty("count").GetInt64());
        Assert.Equal(1, row.GetProperty("sent")[0].GetProperty("count").GetInt64());
        Assert.Equal(4, row.GetProperty("relayRequestsForwarded").GetInt64());
        Assert.Equal(6, row.GetProperty("activeLeases").GetInt64());
    }

    /// <summary>A reversed window is rejected before reading DHCP counters.</summary>
    [Fact]
    public async Task TimeSeries_WithReversedRange_ReturnsBadRequest()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync(factory);
        using HttpResponseMessage response = await client.GetAsync(
            $"{SeriesRoute}?protocol=IPv4&bucket=Hour&fromUtc=2026-01-02T00:00:00Z&toUtc=2026-01-01T00:00:00Z"
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>DHCP statistics require the scope read permission.</summary>
    [Theory]
    [InlineData(SummaryRoute)]
    [InlineData(
        SeriesRoute
            + "?protocol=IPv4&bucket=Hour&fromUtc=2026-01-01T00:00:00Z&toUtc=2026-01-02T00:00:00Z"
    )]
    public async Task Read_WithoutScopePermission_IsForbidden(string route)
    {
        using HttpClient admin = await CreateAuthenticatedClientAsync(factory);
        string user = $"dhcp-stats-{Guid.NewGuid():N}";
        const string password = "Dhcp-Statistics-Test-1234!";
        using HttpResponseMessage create = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(user, password, $"{user}@localhost.local", "DHCP Statistics")
        );
        create.EnsureSuccessStatusCode();
        using HttpClient client = await CreateAuthenticatedClientAsync(factory, user, password);
        using HttpResponseMessage response = await client.GetAsync(route);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private WebApplicationFactory<Program> StartDhcpHost(bool relay) =>
        factory.CreateSecondHost(builder =>
            builder
                .UseSetting($"{Dhcpv4ProtocolOptions.SectionName}:Enable", "true")
                .UseSetting($"{Dhcpv4ProtocolOptions.SectionName}:ServerPort", "0")
                .UseSetting($"{Dhcpv4RelayOptions.SectionName}:Enable", relay ? "true" : "false")
        );

    private static async Task<HttpClient> CreateAuthenticatedClientAsync(
        WebApplicationFactory<Program> host,
        string user = NinlilDnsWebApplicationFactory.AdminUserName,
        string password = NinlilDnsWebApplicationFactory.AdminPassword
    )
    {
        HttpClient client = host.CreateClient();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(user, password)
        );
        response.EnsureSuccessStatusCode();
        LoginResponse login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );
        return client;
    }
}
