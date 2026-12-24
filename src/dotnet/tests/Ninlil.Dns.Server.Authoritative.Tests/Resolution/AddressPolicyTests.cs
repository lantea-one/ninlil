using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Health;
using Ninlil.Dns.Server.Core.ClientIdentity;
using Type = Ninlil.Dns.Common.Enum.DnsResourceRecordTypeEnum;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Resolution;

/// <summary>Tests address views with SQLite zones, a mutable network match and simulated service health.</summary>
public sealed class AddressPolicyTests : IClientNetworkGroupResolver, IRecordHealth
{
    private const string Apex = "zone.test";
    private const string Target = "edge.zone.test";
    private readonly Guid group = Guid.NewGuid();
    private Guid? match;
    private readonly HashSet<IPAddress> healthy = [];

    /// <inheritdoc/>
    public ValueTask<Guid?> ResolveAsync(IPAddress peer, CancellationToken stoppingToken = default)
    {
        Assert.Equal(IPAddress.Loopback, peer);
        return ValueTask.FromResult(match);
    }

    /// <inheritdoc/>
    public bool IsHealthy(IPAddress address) => healthy.Contains(address);

    private async Task<AuthoritativeTestZoneHost> CreateAsync(params TestRecord[] records)
    {
        AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync(
            configureServices: services =>
            {
                services.AddSingleton<IClientNetworkGroupResolver>(this);
                services.AddSingleton<IRecordHealth>(this);
            }
        );
        await host.AddZoneAsync(Apex, records);
        await host.AddZoneAsync("shop.test", [], anameTarget: Target);
        await host.StartAsync();
        return host;
    }

    private static string Address(DnsMessage message) =>
        new IPAddress(
            Assert.Single(DnsMessageReader.Read(DnsMessageWriter.Write(message)).Answers).Data
        ).ToString();

    /// <summary>Aliases see the same per-family override as direct lookups. The public cache remains unscoped.</summary>
    [Fact]
    public async Task Resolve_GroupChanges_UsesCurrentViewForAddressesAndAliases()
    {
        await using AuthoritativeTestZoneHost host = await CreateAsync(
            TestRecord.A(Target, "192.0.2.1"),
            TestRecord.A(Target, "192.0.2.2") with
            {
                ClientGroupId = group,
            },
            TestRecord.A(Target, "192.0.2.3") with
            {
                ClientGroupId = Guid.NewGuid(),
            },
            new TestRecord(Target, Type.Aaaa, new AaaaRecordData(IPAddress.Parse("2001:db8::1"))),
            TestRecord.Cname("link.zone.test", Target)
        );
        foreach (Guid? current in new Guid?[] { null, group, null })
        {
            match = current;
            string expected = current.HasValue ? "192.0.2.2" : "192.0.2.1";
            Assert.Equal(expected, Address(await host.QueryAsync(Target, Type.A)));
            Assert.Equal(expected, Address(await host.QueryAsync("shop.test", Type.A)));
            DnsMessage alias = await host.QueryAsync("link.zone.test", Type.A);
            Assert.Equal(2, alias.Answers.Count);
            Assert.Equal(IPAddress.Parse(expected), new IPAddress(alias.Answers[1].Data));
            Assert.Equal("2001:db8::1", Address(await host.QueryAsync(Target, Type.Aaaa)));
        }
        CachedZone zone = host
            .Services.GetRequiredService<AuthoritativeZoneCache>()
            .FindZone(DnsName.Parse(Target), Type.A);
        Assert.DoesNotContain(zone.GetAllRecords(), r => r.HasAnswerPolicy());
        Assert.Single(zone.GetRecords(DnsName.Parse(Target), Type.A));
    }

    /// <summary>Private owners and ancestors cannot suppress a public wildcard or create visible names.</summary>
    [Fact]
    public async Task Resolve_PrivateBranch_ChangesClosestEncloserOnlyForMatchingNetwork()
    {
        await using AuthoritativeTestZoneHost host = await CreateAsync(
            TestRecord.A("*.zone.test", "192.0.2.1"),
            TestRecord.A("one.branch.zone.test", "192.0.2.2") with
            {
                ClientGroupId = group,
            },
            TestRecord.A("*.inner.zone.test", "192.0.2.3") with
            {
                ClientGroupId = group,
            }
        );
        Assert.Equal("192.0.2.1", Address(await host.QueryAsync("two.branch.zone.test", Type.A)));
        Assert.Equal("192.0.2.1", Address(await host.QueryAsync("two.inner.zone.test", Type.A)));
        match = group;
        Assert.Equal(
            DnsResponseCodeEnum.NxDomain,
            (await host.QueryAsync("two.branch.zone.test", Type.A)).ResponseCode
        );
        Assert.Equal("192.0.2.3", Address(await host.QueryAsync("two.inner.zone.test", Type.A)));
        DnsMessage nodata = await host.QueryAsync("one.branch.zone.test", Type.Aaaa);
        Assert.Equal(DnsResponseCodeEnum.NoError, nodata.ResponseCode);
        Assert.Empty(nodata.Answers);
    }

    /// <summary>Failed private targets stay private, including when reached through an alias.</summary>
    [Fact]
    public async Task Resolve_AllPrivateTargetsDown_ReturnsFailureWithoutPublicFallback()
    {
        match = group;
        await using AuthoritativeTestZoneHost host = await CreateAsync(
            TestRecord.A(Target, "192.0.2.1"),
            TestRecord.A(Target, "192.0.2.2") with
            {
                ClientGroupId = group,
                FailoverPriority = 0,
            },
            TestRecord.Cname("link.zone.test", Target),
            TestRecord.A("*.pool.zone.test", "192.0.2.3") with
            {
                FailoverPriority = 0,
            }
        );
        foreach (
            string name in new[] { Target, "link.zone.test", "shop.test", "one.pool.zone.test" }
        )
        {
            DnsMessage failed = await host.QueryAsync(name, Type.A);
            Assert.Equal(DnsResponseCodeEnum.ServerFailure, failed.ResponseCode);
            Assert.Empty(failed.Answers);
        }
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            (await host.QueryAsync(Target, Type.Aaaa)).ResponseCode
        );
        healthy.Add(IPAddress.Parse("192.0.2.2"));
        Assert.Equal("192.0.2.2", Address(await host.QueryAsync(Target, Type.A)));
    }

    /// <summary>The best healthy tier wins as a unit and a plain address remains the last resort.</summary>
    [Fact]
    public async Task Resolve_ChangingAvailability_ServesBestTierWithBoundedTtl()
    {
        await using AuthoritativeTestZoneHost host = await CreateAsync(
            TestRecord.A(Target, "192.0.2.1") with
            {
                FailoverPriority = 0,
            },
            TestRecord.A(Target, "192.0.2.2") with
            {
                FailoverPriority = 0,
                TimeToLiveSeconds = 7,
            },
            TestRecord.A(Target, "192.0.2.3") with
            {
                FailoverPriority = 65535,
            },
            TestRecord.A(Target, "192.0.2.4")
        );
        DnsMessage fallback = await host.QueryAsync(Target, Type.A);
        Assert.Equal("192.0.2.4", Address(fallback));
        Assert.InRange(Assert.Single(fallback.Answers).TimeToLive, 1u, 30u);
        healthy.Add(IPAddress.Parse("192.0.2.3"));
        Assert.Equal("192.0.2.3", Address(await host.QueryAsync(Target, Type.A)));
        healthy.Add(IPAddress.Parse("192.0.2.1"));
        healthy.Add(IPAddress.Parse("192.0.2.2"));
        DnsMessage best = await host.QueryAsync(Target, Type.A);
        Assert.Equal(
            new[] { "192.0.2.1", "192.0.2.2" },
            best.Answers.Select(a => new IPAddress(a.Data).ToString()).Order()
        );
        Assert.All(best.Answers, a => Assert.Equal(7u, a.TimeToLive));
        healthy.Clear();
        Assert.Equal("192.0.2.4", Address(await host.QueryAsync(Target, Type.A)));
    }

    /// <summary>A private-only owner is absent outside its group, even to a minimal ANY query.</summary>
    [Fact]
    public async Task Resolve_PrivateOnlyIpv6_UsesScopedFallbackAndHidesOwnerFromOtherGroups()
    {
        TestRecord first = new(
            Target,
            Type.Aaaa,
            new AaaaRecordData(IPAddress.Parse("2001:db8::2")),
            ClientGroupId: group,
            FailoverPriority: 1
        );
        TestRecord fallback = new(
            Target,
            Type.Aaaa,
            new AaaaRecordData(IPAddress.Parse("2001:db8::3")),
            ClientGroupId: group
        );
        await using AuthoritativeTestZoneHost host = await CreateAsync(first, fallback);
        foreach (Type type in new[] { Type.Aaaa, Type.Any, Type.Txt })
            Assert.Equal(
                DnsResponseCodeEnum.NxDomain,
                (await host.QueryAsync(Target, type)).ResponseCode
            );
        match = group;
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            (await host.QueryAsync(Target, Type.Any)).ResponseCode
        );
        Assert.Equal("2001:db8::3", Address(await host.QueryAsync(Target, Type.Aaaa)));
        healthy.Add(IPAddress.Parse("2001:db8::2"));
        Assert.Equal("2001:db8::2", Address(await host.QueryAsync(Target, Type.Aaaa)));
    }

    /// <summary>Referrals carry ordinary glue only, even for clients in a matching network.</summary>
    [Fact]
    public async Task Resolve_DelegatedName_OmitsScopedGlue()
    {
        match = group;
        await using AuthoritativeTestZoneHost host = await CreateAsync(
            TestRecord.Ns("child.zone.test", "ns.child.zone.test"),
            TestRecord.A("ns.child.zone.test", "192.0.2.1"),
            TestRecord.A("ns.child.zone.test", "192.0.2.2") with
            {
                ClientGroupId = group,
            }
        );
        DnsMessage response = await host.QueryAsync("www.child.zone.test", Type.A);
        Assert.False(response.IsAuthoritativeAnswer);
        Assert.Empty(response.Answers);
        Assert.Equal(
            IPAddress.Parse("192.0.2.1"),
            new IPAddress(Assert.Single(response.AdditionalRecords).Data)
        );
    }

    /// <summary>The wildcard source can exist solely because it has a descendant (RFC 4592 §3.3.1).</summary>
    [Fact]
    public async Task Resolve_PrivateEmptyWildcardSource_ReturnsNoDataOnlyInItsView()
    {
        await using AuthoritativeTestZoneHost host = await CreateAsync(
            TestRecord.A("leaf.*.zone.test", "192.0.2.8") with
            {
                ClientGroupId = group,
            }
        );
        Assert.Equal(
            DnsResponseCodeEnum.NxDomain,
            (await host.QueryAsync(Target, Type.A)).ResponseCode
        );
        match = group;
        DnsMessage result = await host.QueryAsync(Target, Type.A);
        Assert.Equal(DnsResponseCodeEnum.NoError, result.ResponseCode);
        Assert.Empty(result.Answers);
        Assert.Equal(Type.Soa, Assert.Single(result.AuthorityRecords).Type);
    }
}
