using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises lease-to-reservation requests on the shared web host with separately
///     seeded scopes and leases.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class DhcpLeaseReservationTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>Copies the lease's identity, address and host name into an enabled reservation.</summary>
    [Fact]
    public async Task Reserve_ForAnActiveLease_CreatesAReservationWithItsAddress()
    {
        using HttpClient client = await SignInAsync();
        LeaseEntity lease = await SeedLeaseAsync();

        using HttpResponseMessage response = await ReserveAsync(client, lease.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        DhcpReservationDetail reservation =
            await response.Content.ReadFromJsonAsync<DhcpReservationDetail>();
        Assert.Equal(lease.ScopeId, reservation.ScopeId);
        Assert.Equal(lease.ClientIdentifier, reservation.ClientIdentifier);
        Assert.Equal(lease.IpAddress, reservation.IpAddress);
        Assert.Equal(lease.HostName, reservation.HostName);
        Assert.False(reservation.IsDisabled);
        Assert.NotNull(response.Headers.Location);
        DhcpReservationDetail loaded = await client.GetFromJsonAsync<DhcpReservationDetail>(
            response.Headers.Location
        );
        Assert.Equal(reservation, loaded);
    }

    /// <summary>Resolves the scope by its id when the stored display name is stale.</summary>
    [Fact]
    public async Task Reserve_ForALeaseWhoseScopeWasRenamed_UsesTheSameScopeId()
    {
        using HttpClient client = await SignInAsync();
        LeaseEntity lease = await SeedLeaseAsync();
        await using (AsyncServiceScope db = factory.Services.CreateAsyncScope())
        {
            IDhcpScopeRepository scopes =
                db.ServiceProvider.GetRequiredService<IDhcpScopeRepository>();
            DhcpScopeEntity scope = await scopes.GetByIdAsync(lease.ScopeId);
            scope.Name = $"renamed-{Guid.NewGuid():N}";
            scopes.Update(scope);
            await db.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        using HttpResponseMessage response = await ReserveAsync(client, lease.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        DhcpReservationDetail reservation =
            await response.Content.ReadFromJsonAsync<DhcpReservationDetail>();
        Assert.Equal(lease.ScopeId, reservation.ScopeId);
        Assert.Equal(lease.IpAddress, reservation.IpAddress);
    }

    /// <summary>Each per-scope uniqueness rule rejects a conflicting reservation.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reserve_WhenTheClientOrAddressIsReserved_ReturnsConflict(bool duplicateClient)
    {
        using HttpClient client = await SignInAsync();
        LeaseEntity lease = await SeedLeaseAsync();
        using HttpResponseMessage created = await client.PostAsJsonAsync(
            $"/api/dhcp-scopes/{lease.ScopeId}/reservations",
            new DhcpReservationWriteRequest(
                duplicateClient ? lease.ClientIdentifier : "02:00:00:00:00:02",
                duplicateClient ? "192.0.2.41" : lease.IpAddress
            )
        );
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using HttpResponseMessage response = await ReserveAsync(client, lease.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    /// <summary>Rejects an address reservation from a DHCPv6 prefix delegation.</summary>
    [Fact]
    public async Task Reserve_ForAPrefixLease_ReturnsBadRequest()
    {
        using HttpClient client = await SignInAsync();
        LeaseEntity lease = await SeedLeaseAsync(prefixDelegation: true);

        using HttpResponseMessage response = await ReserveAsync(client, lease.Id);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Rejects leases that cannot supply a valid current address binding.</summary>
    [Theory]
    [InlineData(LeaseStateEnum.Offered, "02:00:00:00:00:01", "192.0.2.40", false)]
    [InlineData(LeaseStateEnum.Expired, "declined:192.0.2.40", "192.0.2.40", false)]
    [InlineData(LeaseStateEnum.Released, "02:00:00:00:00:01", "192.0.2.40", false)]
    [InlineData(LeaseStateEnum.Active, "02:00:00:00:00:01", "192.0.2.40", true)]
    [InlineData(LeaseStateEnum.Active, "invalid", "192.0.2.40", false)]
    [InlineData(LeaseStateEnum.Active, "02:00:00:00:00:01", "2001:db8::40", false)]
    public async Task Reserve_ForAnInvalidAddressLease_ReturnsBadRequest(
        LeaseStateEnum state,
        string identifier,
        string address,
        bool elapsed
    )
    {
        using HttpClient client = await SignInAsync();
        LeaseEntity lease = await SeedLeaseAsync(configureLease: row =>
        {
            row.State = state;
            row.ClientIdentifier = identifier;
            row.IpAddress = address;
            if (elapsed)
                row.LeaseExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        });

        using HttpResponseMessage response = await ReserveAsync(client, lease.Id);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Allows an operator to prepare a reservation before enabling its scope.</summary>
    [Fact]
    public async Task Reserve_ForALeaseInADisabledScope_CreatesAReservation()
    {
        using HttpClient client = await SignInAsync();
        LeaseEntity lease = await SeedLeaseAsync(disabledScope: true);

        using HttpResponseMessage response = await ReserveAsync(client, lease.Id);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    /// <summary>Distinguishes missing resources from invalid lease data.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reserve_WhenTheLeaseOrItsScopeIsMissing_ReturnsNotFound(bool missingScope)
    {
        using HttpClient client = await SignInAsync();
        Guid leaseId = missingScope
            ? (await SeedLeaseAsync(configureLease: row => row.ScopeId = Guid.NewGuid())).Id
            : Guid.NewGuid();

        using HttpResponseMessage response = await ReserveAsync(client, leaseId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    /// <summary>Requires a signed-in caller before inspecting the lease.</summary>
    [Fact]
    public async Task Reserve_WithoutAuthentication_ReturnsUnauthorized()
    {
        using HttpClient client = factory.CreateClient();

        using HttpResponseMessage response = await ReserveAsync(client, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Only the existing reservation-write permission can convert a lease.</summary>
    [Theory]
    [InlineData("dhcpleases:manage", HttpStatusCode.Forbidden)]
    [InlineData("dhcpscopes:read", HttpStatusCode.Forbidden)]
    [InlineData("dhcpscopes:write", HttpStatusCode.Created)]
    public async Task Reserve_WithOnlyOneDhcpPermission_RequiresScopeWrite(
        string permission,
        HttpStatusCode expected
    )
    {
        using HttpClient admin = await SignInAsync();
        string name = $"lease-reserve-user-{Guid.NewGuid():N}";
        const string password = "Lease-Reserve-Test-Password-1234!";
        using HttpResponseMessage created = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                name,
                password,
                $"{name}@localhost.local",
                "Lease Reservation Test"
            )
        );
        created.EnsureSuccessStatusCode();
        UserSummary user = await created.Content.ReadFromJsonAsync<UserSummary>();
        try
        {
            using HttpResponseMessage grant = await admin.PostAsJsonAsync(
                $"/api/users/{user.Id}/permissions",
                new UserPermissionRequest(permission)
            );
            Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);

            using HttpClient caller = await SignInAsync(name, password);
            LeaseEntity lease = await SeedLeaseAsync();
            using HttpResponseMessage response = await ReserveAsync(caller, lease.Id);
            Assert.Equal(expected, response.StatusCode);
        }
        finally
        {
            using HttpResponseMessage deleted = await admin.DeleteAsync($"/api/users/{user.Id}");
        }
    }

    private async Task<HttpClient> SignInAsync(
        string name = NinlilDnsWebApplicationFactory.AdminUserName,
        string password = NinlilDnsWebApplicationFactory.AdminPassword
    )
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

    private static Task<HttpResponseMessage> ReserveAsync(HttpClient client, Guid id) =>
        client.PostAsync($"/api/dhcp-leases/{id}/reservation", content: null);

    private async Task<LeaseEntity> SeedLeaseAsync(
        bool prefixDelegation = false,
        bool disabledScope = false,
        Action<LeaseEntity> configureLease = null
    )
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DhcpScopeEntity scope = new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = now,
            Name = $"lease-reservation-{Guid.NewGuid():N}",
            ProtocolVersion = prefixDelegation
                ? InternetProtocolVersionEnum.IPv6
                : InternetProtocolVersionEnum.IPv4,
            Kind = prefixDelegation
                ? DhcpScopeKindEnum.PrefixDelegation
                : DhcpScopeKindEnum.AddressAssignment,
            RangeStartAddress = prefixDelegation ? "2001:db8:40::" : "192.0.2.10",
            RangeEndAddress = prefixDelegation ? "2001:db8:4f::" : "192.0.2.200",
            SubnetPrefixLength = prefixDelegation ? 44 : 24,
            IsDisabled = disabledScope,
        };
        LeaseEntity lease = new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = now,
            ScopeId = scope.Id,
            ScopeName = scope.Name,
            ProtocolVersion = scope.ProtocolVersion,
            ClientIdentifier = prefixDelegation
                ? "00:03:00:01:02:00:00:00:00:01"
                : "02:00:00:00:00:01",
            IpAddress = prefixDelegation ? "2001:db8:40::" : "192.0.2.40",
            PrefixLength = prefixDelegation ? 64 : null,
            HostName = "workstation",
            State = LeaseStateEnum.Active,
            LeaseObtainedAtUtc = now,
            LeaseExpiresAtUtc = now.AddHours(1),
        };
        configureLease?.Invoke(lease);
        await using AsyncServiceScope db = factory.Services.CreateAsyncScope();
        await db.ServiceProvider.GetRequiredService<IDhcpScopeRepository>().AddAsync(scope);
        await db.ServiceProvider.GetRequiredService<ILeaseRepository>().AddAsync(lease);
        await db.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return lease;
    }
}
