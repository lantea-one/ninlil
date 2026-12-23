using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Server.Core.ClientIdentity;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Tests;

/// <summary>
///     These tests select forwarder sets through SQLite snapshots, the client directory and
///     a fixed source mapping. Loopback UDP servers count sends across cache hits and edits.
/// </summary>
public sealed partial class ForwarderQueryResolverTests
{
    private const string Identifier = "02:00:00:00:02:36";

    /// <summary>Only the loopback client has an address mapping in these tests.</summary>
    private sealed class FixedIdentity : IClientIdentityResolver
    {
        /// <inheritdoc />
        public ValueTask<ClientIdentityResolution> ResolveAsync(
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default
        ) =>
            ValueTask.FromResult(
                remoteAddress.Equals(IPAddress.Loopback)
                    ? new ClientIdentityResolution(Identifier, InternetProtocolVersionEnum.IPv4)
                    : null
            );
    }

    /// <summary>Resolve the same name across a client, its group and unrelated clients.</summary>
    [Fact]
    public async Task Resolve_ScopedForwarders_PreferZoneThenClientThenGroupThenGlobal()
    {
        using IServiceScope scope = _provider.CreateScope();
        NinlilDnsContext db = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        DnsClientGroupEntity group = new() { Id = Guid.NewGuid(), Name = "Office" };
        DnsClientEntity client = new()
        {
            Id = Guid.NewGuid(),
            ClientGroupId = group.Id,
            DisplayName = "Laptop",
        };
        db.AddRange(
            group,
            client,
            new DnsClientAddressEntity
            {
                Id = Guid.NewGuid(),
                ClientId = client.Id,
                ClientIdentifier = Identifier,
                ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            }
        );
        await db.SaveChangesAsync();

        using FakeUdpUpstream global = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Parse("192.0.2.1"))
        );
        using FakeUdpUpstream assigned = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Parse("192.0.2.2"))
        );
        using FakeUdpUpstream device = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Parse("192.0.2.3"))
        );
        using FakeUdpUpstream zone = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Parse("192.0.2.4"))
        );
        await SeedForwarderAsync($"127.0.0.1:{global.Port}");
        await SeedForwarderAsync($"127.0.0.1:{assigned.Port}", groupId: group.Id);
        await SeedForwarderAsync($"127.0.0.1:{device.Port}", name: "device", clientId: client.Id);
        ForwarderQueryResolver resolver = CreateResolver(
            _cachingForwardingOptions,
            _cachingRecursiveOptions,
            responseCache: CreateResponseCache(),
            identity: new FixedIdentity()
        );
        async Task<IPAddress> AskAsync(string address = "127.0.0.1")
        {
            DnsQueryContext context = BuildContext(BuildQuery(1, "example.com.")) with
            {
                RemoteAddress = IPAddress.Parse(address),
            };
            DnsQueryResolution result = await resolver.TryResolveAsync(context);
            return FirstAnswerAddress(result.Response);
        }

        Assert.Equal(IPAddress.Parse("192.0.2.3"), await AskAsync());
        Assert.Equal(IPAddress.Parse("192.0.2.1"), await AskAsync("192.0.2.33"));
        int commands = _commands.Count;
        Assert.Equal(IPAddress.Parse("192.0.2.3"), await AskAsync());
        Assert.Equal(commands, _commands.Count);
        Assert.Equal(1, device.QueryCount);
        client.IsDisabled = true;
        await db.SaveChangesAsync();
        Assert.Equal(IPAddress.Parse("192.0.2.1"), await AskAsync());
        client.IsDisabled = false;
        db.DnsForwarders.Single(row => row.Name == "device").IsDisabled = true;
        await db.SaveChangesAsync();
        Assert.Equal(IPAddress.Parse("192.0.2.2"), await AskAsync());
        group.IsDisabled = true;
        await db.SaveChangesAsync();
        Assert.Equal(IPAddress.Parse("192.0.2.1"), await AskAsync());
        group.IsDisabled = false;
        await db.SaveChangesAsync();
        await SeedForwarderZoneAsync("example.com", $"127.0.0.1:{zone.Port}");
        Assert.Equal(IPAddress.Parse("192.0.2.4"), await AskAsync());
        Assert.Equal(1, global.QueryCount);
        Assert.Equal(1, assigned.QueryCount);
        Assert.Equal(1, zone.QueryCount);
    }

    /// <summary>A matched group without its own servers suppresses the default group.</summary>
    [Fact]
    public async Task FindForClient_NetworkAndDohGroups_ChooseOneSetAndRefreshAfterChanges()
    {
        using IServiceScope scope = _provider.CreateScope();
        NinlilDnsContext db = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        Guid office = Guid.NewGuid(),
            tagged = Guid.NewGuid(),
            fallback = Guid.NewGuid();
        DnsClientGroupNetworkEntity network = new()
        {
            Id = Guid.NewGuid(),
            ClientGroupId = office,
            Cidr = "192.0.2.0/24",
        };
        db.AddRange(
            new DnsClientGroupEntity { Id = office, Name = "Office" },
            new DnsClientGroupEntity { Id = tagged, Name = "Tagged" },
            new DnsClientGroupEntity
            {
                Id = fallback,
                Name = "Others",
                IsDefault = true,
            },
            network,
            new DnsClientGroupNetworkEntity
            {
                Id = Guid.NewGuid(),
                ClientGroupId = tagged,
                ClientId = "mobile",
            }
        );
        await db.SaveChangesAsync();
        await SeedForwarderAsync("192.0.2.1");
        await SeedForwarderAsync("192.0.2.2", groupId: fallback);
        await SeedForwarderAsync("192.0.2.3", sortOrder: 10, groupId: tagged);
        using ForwarderSetCache sets = new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _provider.GetRequiredService<IEntityChangeNotifier>(),
            NullLogger<ForwarderSetCache>.Instance
        );
        async Task<ForwarderSet> SelectAsync(string source, string label = null) =>
            await sets.FindForClientAsync(
                BuildContext(BuildQuery(1, "example.org")) with
                {
                    RemoteAddress = IPAddress.Parse(source),
                    ClientId = label,
                },
                default
            );
        Assert.Equal("192.0.2.2", Assert.Single((await SelectAsync("198.51.100.1")).Definitions));
        Assert.Equal("192.0.2.1", Assert.Single((await SelectAsync("192.0.2.10")).Definitions));
        Assert.Equal(
            "192.0.2.3",
            Assert.Single((await SelectAsync("192.0.2.10", "MOBILE")).Definitions)
        );
        await SeedForwarderAsync("192.0.2.5", sortOrder: 15, groupId: office);
        await SeedForwarderAsync("192.0.2.4", sortOrder: 5, groupId: office);
        Assert.Equal(
            new[] { "192.0.2.4", "192.0.2.5" },
            (await SelectAsync("::ffff:192.0.2.10", "mobile")).Definitions
        );
        Assert.Equal(5, (await sets.GetAllDefinitionsAsync()).Count);
        network.Cidr = "198.51.100.0/24";
        await db.SaveChangesAsync();
        Assert.Equal("192.0.2.2", Assert.Single((await SelectAsync("192.0.2.10")).Definitions));
        Assert.Equal(
            "192.0.2.3",
            Assert.Single((await SelectAsync("192.0.2.10", "mobile")).Definitions)
        );
    }

    /// <summary>An identical endpoint in two scopes must populate two answer-cache keys.</summary>
    [Fact]
    public async Task Resolve_SharedAddressAcrossScopes_IsolatesCachedReplies()
    {
        using IServiceScope scope = _provider.CreateScope();
        NinlilDnsContext db = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        Guid group = Guid.NewGuid();
        db.AddRange(
            new DnsClientGroupEntity { Id = group, Name = "Office" },
            new DnsClientGroupNetworkEntity
            {
                Id = Guid.NewGuid(),
                ClientGroupId = group,
                Cidr = "127.0.0.1",
            }
        );
        await db.SaveChangesAsync();
        using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Parse("192.0.2.1"))
        );
        string definition = $"127.0.0.1:{upstream.Port}";
        await SeedForwarderAsync(definition, name: "Public");
        await SeedForwarderAsync(definition, name: "Office", groupId: group);
        ForwarderQueryResolver resolver = CreateCachingResolver(CreateResponseCache());
        DnsQueryContext office = BuildContext(BuildQuery(1, "example.com."));
        DnsQueryContext other = BuildContext(BuildQuery(2, "example.com.")) with
        {
            RemoteAddress = IPAddress.Parse("192.0.2.3"),
        };
        await resolver.TryResolveAsync(office);
        await resolver.TryResolveAsync(other);
        Assert.Equal("Office", office.Outcome.Upstream);
        Assert.Equal("Public", other.Outcome.Upstream);
        Assert.Equal(2, upstream.QueryCount);
    }

    /// <summary>Inactive owners must not keep their servers in the health probe list.</summary>
    [Fact]
    public async Task GetAllDefinitions_ClientDisabledOrDeleted_DropsItsEndpointUntilReenabled()
    {
        using IServiceScope scope = _provider.CreateScope();
        NinlilDnsContext db = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        DnsClientEntity client = new() { Id = Guid.NewGuid(), DisplayName = "Laptop" };
        db.Add(client);
        await db.SaveChangesAsync();
        await SeedForwarderAsync("192.0.2.53", clientId: client.Id);
        using ForwarderSetCache sets = new(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _provider.GetRequiredService<IEntityChangeNotifier>(),
            NullLogger<ForwarderSetCache>.Instance
        );
        Assert.Contains("192.0.2.53", await sets.GetAllDefinitionsAsync());
        client.IsDisabled = true;
        await db.SaveChangesAsync();
        Assert.Empty(await sets.GetAllDefinitionsAsync());
        client.IsDisabled = false;
        await db.SaveChangesAsync();
        Assert.Contains("192.0.2.53", await sets.GetAllDefinitionsAsync());
        db.Remove(client);
        await db.SaveChangesAsync();
        Assert.Empty(await sets.GetAllDefinitionsAsync());
    }

    /// <summary>Validation fetches a separate chain for each scope even on a shared server.</summary>
    [Fact]
    public async Task Dnssec_SameEndpointInDifferentScopes_IsolatesChainLookups()
    {
        DnssecEnvironment environment = new();
        ForwarderQueryResolver resolver = await CreateDnssecResolverAsync(
            environment,
            CreateResponseCache(),
            _cachingForwardingOptions
        );
        async Task AskSignedAsync()
        {
            DnsMessage response = await AskHandledAsync(
                resolver,
                BuildClientQuery("www.example.com", dnssecOk: true)
            );
            Assert.True(response.AuthenticData);
        }

        await AskSignedAsync();
        int first = environment.Upstream.Queries.Count;
        // Force a fresh validation while retaining all forwarded DS and DNSKEY responses.
        Assert.True(environment.TrustCache.Flush() > 0);
        using IServiceScope scope = _provider.CreateScope();
        NinlilDnsContext db = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        Guid group = Guid.NewGuid();
        db.Add(
            new DnsClientGroupEntity
            {
                Id = group,
                Name = "Default",
                IsDefault = true,
            }
        );
        await db.SaveChangesAsync();
        await SeedForwarderAsync("192.0.2.53", groupId: group);
        await AskSignedAsync();
        foreach (DnsResourceRecordTypeEnum type in ChainTypes)
            Assert.Contains(
                environment.Upstream.Queries.Skip(first),
                query => query.Questions[0].Type == type
            );

        int second = environment.Upstream.Queries.Count;
        await AskSignedAsync();
        Assert.Equal(second, environment.Upstream.Queries.Count);
    }
}
