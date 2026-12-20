using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Forwarding.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Tests;

/// <summary>Counts loopback datagrams to distinguish local answers from global and conditional forwarding.</summary>
public sealed partial class ForwarderQueryResolverTests
{
    /// <summary>The global upstream receives discovery queries and the conditional upstream receives private reverse queries.</summary>
    [Theory]
    [InlineData("1.1.168.192.in-addr.arpa", DnsResourceRecordTypeEnum.Ptr, false, false, false)]
    [InlineData("nas", DnsResourceRecordTypeEnum.A, false, false, false)]
    [InlineData("_dns.resolver.arpa", DnsResourceRecordTypeEnum.Svcb, false, true, false)]
    [InlineData("1.1.168.192.in-addr.arpa", DnsResourceRecordTypeEnum.Ptr, true, true, false)]
    [InlineData("1.1.168.192.in-addr.arpa", DnsResourceRecordTypeEnum.Ptr, false, true, true)]
    [InlineData("nas", DnsResourceRecordTypeEnum.A, false, true, true)]
    public async Task Hygiene_WithGlobalOrConditionalForwarders_UsesTheExpectedSource(
        string name,
        DnsResourceRecordTypeEnum type,
        bool conditional,
        bool sent,
        bool disabled
    )
    {
        LocalNetworkGuard guard = disabled
            ? new LocalNetworkGuard(
                new StaticOptionsMonitor<DnsHygieneOptions>(
                    new() { AnswerPrivateReverseLocally = false, KeepSingleLabelNamesLocal = false }
                ),
                []
            )
            : null;
        using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Loopback)
        );
        string endpoint = $"127.0.0.1:{upstream.Port}";
        if (conditional)
            await SeedForwarderZoneAsync("168.192.in-addr.arpa", endpoint);
        else
            await SeedForwarderAsync(endpoint);

        DnsMessage query = BuildQuery(7, name);
        query.Questions[0] = new DnsQuestion(DnsName.Parse(name), type, DnsClassEnum.Internet);
        DnsQueryContext context = BuildContext(query);
        DnsQueryResolution result = await CreateResolver(localNetworkGuard: guard)
            .TryResolveAsync(context);

        Assert.True(result.IsHandled);
        Assert.Equal(sent ? 1 : 0, upstream.QueryCount);
        Assert.Equal(
            sent ? DnsResponseCodeEnum.NoError : DnsResponseCodeEnum.NxDomain,
            result.Response.ResponseCode
        );
        Assert.Equal(
            sent ? DnsAnswerSourceEnum.Forwarder : DnsAnswerSourceEnum.Server,
            context.Outcome.AnswerSource
        );
        if (!sent && type == DnsResourceRecordTypeEnum.Ptr)
            Assert.Equal(
                DnsResourceRecordTypeEnum.Soa,
                Assert.Single(result.Response.AuthorityRecords).Type
            );
        else
            Assert.Empty(result.Response.AuthorityRecords);
    }

    /// <summary>Only private addresses selected by the live policy disappear from upstream answers.</summary>
    [Theory]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, true, false, true)]
    public async Task RebindProtection_UpstreamAddressSet_ReturnsPermittedRecords(
        bool enabled,
        bool hasPrivate,
        bool hasPublic,
        bool exempt
    )
    {
        DnsName name = DnsName.Parse("www.example.com");
        DnsHygieneOptions options = new()
        {
            RebindProtection = enabled,
            RebindProtectionExemptDomains = exempt ? ["example.com"] : [],
        };
        LocalNetworkGuard guard = new(new StaticOptionsMonitor<DnsHygieneOptions>(options), []);
        List<DnsResourceRecord> records = [];
        if (hasPrivate)
            records.Add(Address("192.168.1.10"));
        if (hasPublic)
            records.Add(Address("93.184.215.14"));

        DnsMessage upstreamReply = new() { IsResponse = true, Answers = records };
        using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
            DnsMessageWriter.Write(upstreamReply)
        );
        await SeedForwarderAsync($"127.0.0.1:{upstream.Port}");
        DnsQueryContext context = BuildContext(BuildQuery(7, "www.example.com"));
        ForwarderQueryResolver resolver = CreateResolver(localNetworkGuard: guard);

        DnsQueryResolution result = await resolver.TryResolveAsync(context);
        Assert.True(result.IsHandled);
        Assert.Equal(DnsResponseCodeEnum.NoError, result.Response.ResponseCode);
        Assert.Equal(DnsAnswerSourceEnum.Forwarder, context.Outcome.AnswerSource);
        Assert.Equal(
            enabled && hasPrivate && !exempt ? DnsBlockKindEnum.Rebind : (DnsBlockKindEnum?)null,
            context.Outcome.BlockKind
        );
        List<string> expected = [];
        if (hasPrivate && (!enabled || exempt))
            expected.Add("192.168.1.10");
        if (hasPublic)
            expected.Add("93.184.215.14");
        Assert.Equal(
            expected,
            result.Response.Answers.Select(r => new IPAddress(r.Data).ToString())
        );

        DnsResourceRecord Address(string text) =>
            new(
                name,
                DnsResourceRecordTypeEnum.A,
                DnsClassEnum.Internet,
                300,
                IPAddress.Parse(text).GetAddressBytes()
            );
    }

    /// <summary>Changing protection immediately changes cached replies while retaining the upstream address.</summary>
    [Fact]
    public async Task RebindProtection_CachedAddress_UsesCurrentPolicyOnEveryHit()
    {
        using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Parse("192.168.1.10"))
        );
        await SeedForwarderAsync($"127.0.0.1:{upstream.Port}");
        DnsHygieneOptions options = new();
        LocalNetworkGuard guard = new(new StaticOptionsMonitor<DnsHygieneOptions>(options), []);
        ForwarderQueryResolver resolver = CreateResolver(
            _cachingForwardingOptions,
            _cachingRecursiveOptions,
            responseCache: CreateResponseCache(),
            localNetworkGuard: guard
        );
        foreach (bool enabled in new[] { false, true, false })
        {
            options.RebindProtection = enabled;
            DnsQueryContext context = BuildContext(BuildQuery(7, "example.com"));
            DnsQueryResolution result = await resolver.TryResolveAsync(context);
            Assert.Equal(DnsResponseCodeEnum.NoError, result.Response.ResponseCode);
            Assert.Equal(enabled ? 0 : 1, result.Response.Answers.Count);
        }

        Assert.Equal(1, upstream.QueryCount);
    }
}
