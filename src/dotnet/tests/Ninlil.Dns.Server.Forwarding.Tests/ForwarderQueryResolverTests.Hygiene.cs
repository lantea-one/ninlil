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
}
