using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dns.Common.Enum;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Exercises DHCP scope exclusions, admission and host-name conflict settings through the shared admin API host.</summary>
[Collection(WebTestCollection.Name)]
public sealed class DhcpScopePolicyTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>The API persists the chosen fallback and leaves it alone when an unrelated field changes.</summary>
    [Fact]
    public async Task ScopeWrites_WithHostNameConflictPolicy_RoundTripTheSelectedPolicy()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        var body = JsonSerializer.SerializeToNode(AddressScope(), JsonSerializerOptions.Web);
        body["hostNameConflictPolicy"] = "AppendSuffix";
        using HttpResponseMessage create = await client.PostAsJsonAsync("/api/dhcp-scopes", body);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var detail = await create.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("AppendSuffix", detail.GetProperty("hostNameConflictPolicy").GetString());
        string route = $"/api/dhcp-scopes/{detail.GetProperty("id").GetGuid()}";
        using HttpResponseMessage unrelated = await client.PatchAsJsonAsync(
            route,
            new { comments = "keep policy" }
        );
        Assert.Equal(HttpStatusCode.NoContent, unrelated.StatusCode);
        Assert.Equal(
            "AppendSuffix",
            (await client.GetFromJsonAsync<JsonElement>(route))
                .GetProperty("hostNameConflictPolicy")
                .GetString()
        );

        using HttpResponseMessage patch = await client.PatchAsJsonAsync(
            route,
            new { hostNameConflictPolicy = "Refuse" }
        );
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        Assert.Equal(
            "Refuse",
            (await client.GetFromJsonAsync<JsonElement>(route))
                .GetProperty("hostNameConflictPolicy")
                .GetString()
        );

        using HttpResponseMessage put = await client.PutAsJsonAsync(route, body);
        Assert.Equal(HttpStatusCode.NoContent, put.StatusCode);
        Assert.Equal(
            "AppendSuffix",
            (await client.GetFromJsonAsync<JsonElement>(route))
                .GetProperty("hostNameConflictPolicy")
                .GetString()
        );
    }

    /// <summary>Omitted policies preserve the refusal default. Unknown values cannot change it.</summary>
    [Fact]
    public async Task ScopeWrites_WithUnknownHostNameConflictPolicy_ReturnBadRequest()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        var body = JsonSerializer
            .SerializeToNode(AddressScope(), JsonSerializerOptions.Web)
            .AsObject();
        body.Remove("hostNameConflictPolicy");
        using HttpResponseMessage create = await client.PostAsJsonAsync("/api/dhcp-scopes", body);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var detail = await create.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Refuse", detail.GetProperty("hostNameConflictPolicy").GetString());
        string route = $"/api/dhcp-scopes/{detail.GetProperty("id").GetGuid()}";

        foreach (string invalid in new[] { "Overwrite", "99" })
        {
            var invalidBody = JsonSerializer.SerializeToNode(
                AddressScope(),
                JsonSerializerOptions.Web
            );
            invalidBody["hostNameConflictPolicy"] = invalid;
            using HttpResponseMessage post = await client.PostAsJsonAsync(
                "/api/dhcp-scopes",
                invalidBody
            );
            Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
            using HttpResponseMessage patch = await client.PatchAsJsonAsync(
                route,
                new { hostNameConflictPolicy = invalid }
            );
            Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);
        }
        Assert.Equal(
            "Refuse",
            (await client.GetFromJsonAsync<JsonElement>(route))
                .GetProperty("hostNameConflictPolicy")
                .GetString()
        );
    }

    /// <summary>An exclusion must be wholly inside the scope's address pool.</summary>
    [Fact]
    public async Task Create_WithAnExclusionOutsideTheRange_ReturnsBadRequest()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        DhcpScopeWriteRequest request = AddressScope();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/dhcp-scopes",
            request with
            {
                ExcludedRanges = [$"{request.RangeStartAddress}-{AddressInSubnet(request, 201)}"],
            }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("excludedRanges", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Prefix-delegation scopes cannot exclude individual addresses.</summary>
    [Fact]
    public async Task Create_WithExclusionsOnAPrefixDelegationScope_ReturnsBadRequest()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        (string start, _, int prefixLength) = DhcpTestScopeRanges.NextIPv6();
        string network = start[..start.LastIndexOf("::", StringComparison.Ordinal)] + "::";
        DhcpScopeWriteRequest request = new(
            $"policy-{Guid.NewGuid():N}",
            InternetProtocolVersionEnum.IPv6,
            network,
            network,
            prefixLength,
            TimeSpan.FromHours(1),
            TimeSpan.FromDays(1),
            Kind: DhcpScopeKindEnum.PrefixDelegation,
            DelegatedPrefixLength: 64
        )
        {
            ExcludedRanges = [network],
        };

        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/dhcp-scopes",
            request
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("excludedRanges", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Scope writes persist both fields and cannot narrow the pool across a retained exclusion.</summary>
    [Fact]
    public async Task ScopeWrites_WithExclusionsAndKnownClientPolicy_ValidateAndRoundTripTheSettings()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        DhcpScopeWriteRequest request = AddressScope();
        string first = request.RangeStartAddress;
        request = request with { ExcludedRanges = [first], KnownClientsOnly = true };
        using HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/dhcp-scopes",
            request
        );
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        DhcpScopeDetail created = await create.Content.ReadFromJsonAsync<DhcpScopeDetail>();
        Assert.Equal(first, Assert.Single(created.ExcludedRanges));
        Assert.True(created.KnownClientsOnly);
        string route = $"/api/dhcp-scopes/{created.Id}";

        using HttpResponseMessage invalid = await client.PatchAsJsonAsync(
            route,
            new { rangeStartAddress = AddressInSubnet(request, 11) }
        );
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("excludedRanges", await invalid.Content.ReadAsStringAsync());

        string next = AddressInSubnet(request, 11);
        using HttpResponseMessage patch = await client.PatchAsJsonAsync(
            route,
            new { excludedRanges = new[] { next }, knownClientsOnly = false }
        );
        Assert.Equal(HttpStatusCode.NoContent, patch.StatusCode);
        DhcpScopeDetail patched = await client.GetFromJsonAsync<DhcpScopeDetail>(route);
        Assert.Equal(next, Assert.Single(patched.ExcludedRanges));
        Assert.False(patched.KnownClientsOnly);

        using HttpResponseMessage replace = await client.PutAsJsonAsync(
            route,
            request with
            {
                ExcludedRanges = [],
            }
        );
        Assert.Equal(HttpStatusCode.NoContent, replace.StatusCode);
        DhcpScopeDetail replaced = await client.GetFromJsonAsync<DhcpScopeDetail>(route);
        Assert.Empty(replaced.ExcludedRanges);
        Assert.True(replaced.KnownClientsOnly);
    }

    private async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );
        response.EnsureSuccessStatusCode();
        LoginResponse login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );
        return client;
    }

    private static DhcpScopeWriteRequest AddressScope()
    {
        (string start, string end, int prefixLength) = DhcpTestScopeRanges.NextIPv4();
        return new(
            $"policy-{Guid.NewGuid():N}",
            InternetProtocolVersionEnum.IPv4,
            start,
            end,
            prefixLength,
            TimeSpan.FromHours(1),
            TimeSpan.FromDays(1)
        );
    }

    private static string AddressInSubnet(DhcpScopeWriteRequest scope, int octet) =>
        scope.RangeStartAddress[..scope.RangeStartAddress.LastIndexOf('.')] + "." + octet;
}
