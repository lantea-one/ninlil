using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Resolution;
using Type = Ninlil.Dns.Common.Enum.DnsResourceRecordTypeEnum;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Resolution;

/// <summary>Uses the SQLite zone host and dispatcher to exercise apex aliases without network access.</summary>
public sealed class AnameResolutionTests
{
    private const string Apex = "shop.test";
    private const string Target = "edge.example.test";

    /// <summary>The only synthesized records on the wire belong to the client question.</summary>
    [Theory]
    [InlineData(Type.A, "192.0.2.4")]
    [InlineData(Type.Aaaa, "2001:db8::4")]
    public async Task Query_ApexAlias_ReturnsOnlyRequestedAddressesAtApex(Type type, string address)
    {
        await using AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync();
        await host.AddZoneAsync(Apex, [TestRecord.Ns(Apex, "ns.shop.test")], anameTarget: Target);
        await host.AddZoneAsync(
            "example.test",
            [
                TestRecord.A(Target, "192.0.2.4") with
                {
                    TimeToLiveSeconds = 45,
                },
                new TestRecord(
                    Target,
                    Type.Aaaa,
                    new AaaaRecordData(IPAddress.Parse("2001:db8::4")),
                    45
                ),
            ]
        );
        await host.StartAsync();
        DnsMessage response = DnsMessageReader.Read(
            DnsMessageWriter.Write(await host.QueryAsync(Apex, type, true))
        );
        Assert.True(response.IsAuthoritativeAnswer);
        Assert.False(response.AuthenticData);
        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        DnsResourceRecord answer = Assert.Single(response.Answers);
        Assert.Equal(DnsName.Parse(Apex), answer.Name);
        Assert.Equal(type, answer.Type);
        Assert.Equal(IPAddress.Parse(address), new IPAddress(answer.Data));
        Assert.Equal(45u, answer.TimeToLive);
        Assert.Empty(response.AdditionalRecords);
        Assert.Empty(response.AuthorityRecords);
        Assert.Equal(Type.NS, Assert.Single((await host.QueryAsync(Apex, Type.NS)).Answers).Type);
        Assert.Equal(Type.Soa, Assert.Single((await host.QueryAsync(Apex, Type.Soa)).Answers).Type);
        Assert.Empty((await host.QueryAsync(Apex, Type.Cname)).Answers);
        Assert.Equal(
            DnsResponseCodeEnum.NxDomain,
            (await host.QueryAsync("other." + Apex, type)).ResponseCode
        );
    }

    /// <summary>A loop through two apex aliases cannot turn into an unbounded dispatcher call.</summary>
    [Fact]
    public async Task Query_Loop_ReturnsServerFailure()
    {
        await using AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync();
        await host.AddZoneAsync(Apex, [], anameTarget: Target);
        await host.AddZoneAsync(Target, [], anameTarget: Apex);
        await host.StartAsync();
        DnsMessage result = await host.QueryAsync(Apex, Type.A);
        Assert.Equal(DnsResponseCodeEnum.ServerFailure, result.ResponseCode);
        Assert.Empty(result.Answers);
    }

    /// <summary>Cross-zone CNAME links constrain the TTL of all addresses in the final RRset.</summary>
    [Fact]
    public async Task Query_MixedChain_UsesTheShortestTtlAndOmitsIntermediateOwners()
    {
        await using AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync();
        await host.AddZoneAsync(Apex, [], anameTarget: "middle.test");
        await host.AddZoneAsync("middle.test", [], anameTarget: "alias.middle.test");
        await host.AddZoneAsync(
            "example.test",
            [
                TestRecord.Cname(Target, "final.example.test") with
                {
                    TimeToLiveSeconds = 17,
                },
                TestRecord.A("final.example.test", "192.0.2.8"),
                TestRecord.A("final.example.test", "192.0.2.9"),
            ]
        );
        await host.AddZoneAsync("alias.middle.test", [], anameTarget: Target);
        await host.StartAsync();
        DnsMessage result = await host.QueryAsync(Apex, Type.A);
        Assert.Equal(2, result.Answers.Count);
        Assert.Contains(DnsName.Parse(Target), result.LocalAliasTargets);
        Assert.Contains(DnsName.Parse("final.example.test"), result.LocalAliasTargets);
        Assert.DoesNotContain(DnsName.Parse(Apex), result.LocalAliasTargets);
        Assert.Empty(DnsMessageReader.Read(DnsMessageWriter.Write(result)).LocalAliasTargets);
        Assert.All(
            result.Answers,
            record =>
            {
                Assert.Equal(DnsName.Parse(Apex), record.Name);
                Assert.Equal(Type.A, record.Type);
                Assert.Equal(17u, record.TimeToLive);
            }
        );
    }

    /// <summary>Each family can be overridden independently on a primary zone.</summary>
    [Fact]
    public async Task Query_StaticA_OverridesOnlyIpv4()
    {
        await using AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync();
        await host.AddZoneAsync(Apex, [TestRecord.A(Apex, "192.0.2.50")], anameTarget: Target);
        await host.AddZoneAsync(
            "example.test",
            [
                TestRecord.A(Target, "192.0.2.4"),
                new TestRecord(
                    Target,
                    Type.Aaaa,
                    new AaaaRecordData(IPAddress.Parse("2001:db8::4"))
                ),
            ]
        );
        await host.StartAsync();
        Assert.Equal(
            IPAddress.Parse("192.0.2.50"),
            new IPAddress(Assert.Single((await host.QueryAsync(Apex, Type.A)).Answers).Data)
        );
        Assert.Equal(
            IPAddress.Parse("2001:db8::4"),
            new IPAddress(Assert.Single((await host.QueryAsync(Apex, Type.Aaaa)).Answers).Data)
        );
        Assert.DoesNotContain(
            (await host.QueryAsync(Apex, Type.Any)).Answers,
            a => a.Type == Type.Aaaa
        );
    }

    /// <summary>Missing names and empty RRsets produce a negative answer from the apex zone.</summary>
    [Theory]
    [InlineData("missing.example.test")]
    [InlineData(Target)]
    public async Task Query_MissingAddress_ReturnsApexSoa(string name)
    {
        await using AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync();
        await host.AddZoneAsync(Apex, [], anameTarget: name);
        await host.AddZoneAsync("example.test", [TestRecord.A(Target, "192.0.2.4")]);
        await host.StartAsync();
        DnsMessage result = await host.QueryAsync(Apex, Type.Aaaa);
        Assert.True(result.IsAuthoritativeAnswer);
        Assert.Equal(DnsResponseCodeEnum.NoError, result.ResponseCode);
        Assert.Empty(result.Answers);
        DnsResourceRecord soa = Assert.Single(result.AuthorityRecords);
        Assert.Equal(Type.Soa, soa.Type);
        Assert.Equal(DnsName.Parse(Apex), soa.Name);
    }

    /// <summary>Referrals, unresolvable targets and loops cannot become cacheable NODATA answers.</summary>
    [Theory]
    [InlineData("outside.test")]
    [InlineData("delegated.example.test")]
    [InlineData("loop.example.test")]
    [InlineData("step0.example.test")]
    public async Task Query_IndeterminateTarget_ReturnsServerFailure(string target)
    {
        await using AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync();
        await host.AddZoneAsync(Apex, [], anameTarget: target);
        await host.AddZoneAsync(
            "example.test",
            [
                TestRecord.Ns("delegated.example.test", "ns.example.test"),
                TestRecord.Cname("loop.example.test", Apex),
                .. Enumerable
                    .Range(0, 16)
                    .Select(i =>
                        TestRecord.Cname($"step{i}.example.test", $"step{i + 1}.example.test")
                    ),
                TestRecord.A("step16.example.test", "192.0.2.77"),
            ]
        );
        await host.StartAsync();
        DnsMessage response = await host.QueryAsync(Apex, Type.A);
        Assert.Equal(DnsResponseCodeEnum.ServerFailure, response.ResponseCode);
        Assert.Empty(response.Answers);
        Assert.Empty(response.AuthorityRecords);
    }

    /// <summary>An external lookup uses the caller's recursion policy and supplies only matching data.</summary>
    [Fact]
    public async Task Query_ExternalTarget_IsolatesInternalLookupAndFiltersTheAnswer()
    {
        ExternalResolver external = new();
        await using AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync(
            configureServices: services => services.AddSingleton<IDnsQueryResolver>(external)
        );
        await host.AddZoneAsync(Apex, [], anameTarget: Target);
        await host.StartAsync();
        DnsMessage request = new()
        {
            Id = 5,
            RecursionDesired = true,
            Questions = [new DnsQuestion(DnsName.Parse(Apex), Type.A, DnsClassEnum.Internet)],
        };
        DnsQueryContext client = new(
            request,
            DnsTransportProtocolEnum.Tcp,
            IPAddress.Parse("192.0.2.73"),
            DateTimeOffset.UtcNow,
            RawMessage: [1, 2],
            ClientId: "test-client"
        );
        DnsMessage response = await host
            .Services.GetRequiredService<IDnsQueryDispatcher>()
            .DispatchAsync(client);
        Assert.True(external.Lookup.IsInternalLookup);
        Assert.True(external.Lookup.Request.RecursionDesired);
        Assert.Equal(client.RemoteAddress, external.Lookup.RemoteAddress);
        Assert.Equal(client.ClientId, external.Lookup.ClientId);
        Assert.NotSame(client.Outcome, external.Lookup.Outcome);
        Assert.Null(external.Lookup.RawMessage);
        Assert.False(response.AuthenticData);
        Assert.Equal(5, response.Id);
        Assert.Empty(response.AdditionalRecords);
        Assert.Equal(
            IPAddress.Parse("192.0.2.77"),
            new IPAddress(Assert.Single(response.Answers).Data)
        );
    }

    /// <summary>Answers a dispatched target with unrelated data and an AD flag that cannot apply to the apex.</summary>
    private sealed class ExternalResolver : IDnsQueryResolver
    {
        /// <summary>The lookup presented to an upstream resolver.</summary>
        public DnsQueryContext Lookup { get; private set; }

        /// <inheritdoc/>
        public ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            Lookup = context;
            DnsResourceRecord unrelated = new(
                DnsName.Parse("other.test"),
                Type.A,
                DnsClassEnum.Internet,
                1,
                [192, 0, 2, 10]
            );
            DnsMessage message = new()
            {
                IsResponse = true,
                AuthenticData = true,
                Id = context.Request.Id,
                Questions = [.. context.Request.Questions],
                Answers =
                [
                    unrelated,
                    new DnsResourceRecord(
                        DnsName.Parse(Target),
                        Type.A,
                        DnsClassEnum.Internet,
                        60,
                        [192, 0, 2, 77]
                    ),
                ],
                AdditionalRecords = [unrelated],
            };
            return ValueTask.FromResult(DnsQueryResolution.Handled(message));
        }
    }

    /// <summary>A missing address can reappear as soon as the target negative answer or a chain link expires.</summary>
    [Theory]
    [InlineData(60u, 17u, 17u)]
    [InlineData(14u, 45u, 14u)]
    [InlineData(500u, 600u, 300u)]
    public async Task Query_NegativeTarget_CapsApexNegativeTtl(
        uint linkTtl,
        uint negativeTtl,
        uint expected
    )
    {
        await using AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync();
        await host.AddZoneAsync(Apex, [], anameTarget: Target);
        await host.AddZoneAsync(
            "example.test",
            [
                TestRecord.Cname(Target, "missing.example.test") with
                {
                    TimeToLiveSeconds = linkTtl,
                },
                new TestRecord(
                    "example.test",
                    Type.Soa,
                    new SoaRecordData(
                        DnsName.Parse("ns.example.test"),
                        DnsName.Parse("admin.example.test"),
                        1,
                        3600,
                        900,
                        604800,
                        negativeTtl
                    ),
                    3600
                ),
            ]
        );
        await host.StartAsync();
        DnsMessage response = await host.QueryAsync(Apex, Type.A);
        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.Equal(expected, Assert.Single(response.AuthorityRecords).TimeToLive);
    }
}
