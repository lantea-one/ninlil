using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dhcp.Common.Enum;
using Ninlil.Dhcp.Common.Wire;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dhcp.Server.Core.Allocation;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Tests;

/// <summary>Exercises restricted scopes through DHCPv6 SOLICIT and the SQLite reservation and registry repositories.</summary>
public sealed class DhcpKnownClientPolicyTests : IAsyncLifetime
{
    private const string Mac = "02:00:00:00:00:12";
    private static readonly byte[] Duid = Convert.FromHexString("00030001020000000012");
    private readonly Dhcpv6EngineTestHost host = new();
    private DhcpScopeEntity scope;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        await host.InitializeAsync();
        scope = await host.SeedAddressScopeAsync("restricted", "2001:db8::10", "2001:db8::20");
        await using AsyncServiceScope services = host.Host.Services.CreateAsyncScope();
        scope.KnownClientsOnly = true;
        services.ServiceProvider.GetRequiredService<IDhcpScopeRepository>().Update(scope);
        await services.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await host.DisposeAsync();

    /// <summary>A DUID-LL can identify a registered MAC. A discovery requires acknowledgement.</summary>
    [Theory]
    [InlineData(
        DnsClientOriginEnum.Manual,
        false,
        true,
        "ff:12:34:56:78:00:03:00:01:02:00:00:00:00:12"
    )]
    [InlineData(
        DnsClientOriginEnum.Manual,
        false,
        false,
        "ff:12:34:56:78:00:03:00:01:02:00:00:00:00:13"
    )]
    [InlineData(DnsClientOriginEnum.Manual, false, true)]
    [InlineData(DnsClientOriginEnum.Dhcp, false, true)]
    [InlineData(DnsClientOriginEnum.Discovered, false, false)]
    [InlineData(DnsClientOriginEnum.Discovered, true, true)]
    public async Task Solicit_WithLinkedRegistryEntry_OffersAccordingToOrigin(
        DnsClientOriginEnum origin,
        bool acknowledged,
        bool expected,
        string storedIdentifier = Mac
    )
    {
        await using (AsyncServiceScope services = host.Host.Services.CreateAsyncScope())
        {
            Guid clientId = Guid.NewGuid();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            await services
                .ServiceProvider.GetRequiredService<IDnsClientRepository>()
                .AddAsync(
                    new DnsClientEntity
                    {
                        Id = clientId,
                        CreatedAtUtc = now,
                        Origin = origin,
                        IsAcknowledged = acknowledged,
                    }
                );
            await services
                .ServiceProvider.GetRequiredService<IDnsClientAddressRepository>()
                .AddAsync(
                    new DnsClientAddressEntity
                    {
                        Id = Guid.NewGuid(),
                        CreatedAtUtc = now,
                        ClientId = clientId,
                        ClientIdentifier = storedIdentifier,
                        ProtocolVersion = InternetProtocolVersionEnum.IPv4,
                    }
                );
            await services.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        var na = await SolicitAsync();
        if (expected)
            Assert.Single(na.Addresses);
        else
            AssertNoAddresses(na);
    }

    /// <summary>The server returns a status in the requested IA when the client has no registration or reservation.</summary>
    [Fact]
    public async Task Solicit_ForAnUnknownDevice_AdvertisesNoAddressesAvailable() =>
        AssertNoAddresses(await SolicitAsync());

    /// <summary>A reservation identifies the client only in the scope that owns it.</summary>
    [Fact]
    public async Task Solicit_WithAReservationInThisScope_OffersItsReservedAddress()
    {
        string identifier = Dhcpv4ClientIdentifier.Format(Duid);
        var other = await host.SeedAddressScopeAsync("other", "2001:db8:1::10", "2001:db8:1::20");
        DhcpReservationEntity outside = await host.SeedReservationAsync(
            other.Id,
            identifier,
            "2001:db8:1::18"
        );
        await using (AsyncServiceScope services = host.Host.Services.CreateAsyncScope())
        {
            Assert.False(
                await services
                    .ServiceProvider.GetRequiredService<IDhcpKnownClientPolicy>()
                    .IsKnownAsync(scope, identifier, CancellationToken.None)
            );
            services
                .ServiceProvider.GetRequiredService<IDhcpReservationRepository>()
                .Remove(outside);
            await services.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        await host.SeedReservationAsync(scope.Id, identifier, "2001:db8::18");
        Assert.Equal(
            IPAddress.Parse("2001:db8::18"),
            Assert.Single((await SolicitAsync()).Addresses).Address
        );
    }

    private static void AssertNoAddresses(Dhcpv6IdentityAssociationForNonTemporaryAddresses na)
    {
        // RFC 9915 §18.3.9 places the refusal inside the empty IA_NA.
        Assert.Empty(na.Addresses);
        Assert.True(na.Options.TryGetStatusCode(out Dhcpv6StatusCodeEnum status, out _));
        Assert.Equal(Dhcpv6StatusCodeEnum.NoAddressesAvailable, status);
    }

    private async Task<Dhcpv6IdentityAssociationForNonTemporaryAddresses> SolicitAsync()
    {
        Dhcpv6Message message = new()
        {
            MessageType = Dhcpv6MessageTypeEnum.Solicit,
            TransactionId = 1,
        };
        message.SetClientIdentifier(Duid);
        message.SetElapsedTime(TimeSpan.Zero);
        message.AddIdentityAssociationForNonTemporaryAddresses(new() { IdentityAssociationId = 1 });
        Dhcpv6Message response = await host.Handler.HandleRequestAsync(
            message,
            new IPEndPoint(IPAddress.IPv6Loopback, 546),
            CancellationToken.None
        );
        Assert.Equal(Dhcpv6MessageTypeEnum.Advertise, response.MessageType);
        Assert.True(
            response.TryGetIdentityAssociationsForNonTemporaryAddresses(out var associations)
        );
        return Assert.Single(associations);
    }
}
