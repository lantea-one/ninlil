using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Recursive.Resolution;
using Ninlil.Dns.Server.Recursive.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Recursive.Tests;

/// <summary>Counts iterative lookups for private reverse, bare and discovery names with recursion permitted.</summary>
public sealed class RecursiveQueryResolverHygieneTests
{
    /// <summary>Local answers complete before the resolver consults the iterative engine.</summary>
    [Theory]
    [InlineData("1.1.168.192.in-addr.arpa", DnsResourceRecordTypeEnum.Ptr, false, false)]
    [InlineData("nas", DnsResourceRecordTypeEnum.A, false, false)]
    [InlineData("_dns.resolver.arpa", DnsResourceRecordTypeEnum.Svcb, true, false)]
    [InlineData("1.1.168.192.in-addr.arpa", DnsResourceRecordTypeEnum.Ptr, true, true)]
    [InlineData("nas", DnsResourceRecordTypeEnum.A, true, true)]
    public async Task Hygiene_WithRecursionAllowed_UsesTheExpectedSource(
        string text,
        DnsResourceRecordTypeEnum type,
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
        DnsName name = DnsName.Parse(text);
        FakeIterativeResolutionEngine engine = new();
        engine.AddResult(
            name,
            type,
            new IterativeResolutionResult(RecursiveResolutionStatusEnum.Success, [], [], null, [])
        );
        RecursiveQueryResolver resolver = new(
            engine,
            new UnreachableDnssecValidator(),
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new() { EnableRecursion = true, EnableDnssecValidation = false }
            ),
            localNetworkGuard: guard
        );
        DnsQueryContext context = new(
            new DnsMessage
            {
                RecursionDesired = true,
                Questions = [new DnsQuestion(name, type, DnsClassEnum.Internet)],
            },
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            DateTimeOffset.UtcNow
        );
        DnsQueryResolution result = await resolver.TryResolveAsync(context);

        Assert.True(result.IsHandled);
        Assert.Equal(sent ? 1 : 0, engine.QueryCount);
        Assert.Equal(
            sent ? DnsResponseCodeEnum.NoError : DnsResponseCodeEnum.NxDomain,
            result.Response.ResponseCode
        );
        Assert.Equal(
            sent ? DnsAnswerSourceEnum.Recursive : DnsAnswerSourceEnum.Server,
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

        FakeIterativeResolutionEngine engine = new();
        engine.AddResult(
            name,
            DnsResourceRecordTypeEnum.A,
            new IterativeResolutionResult(
                RecursiveResolutionStatusEnum.Success,
                records,
                [],
                null,
                []
            )
        );
        RecursiveQueryResolver resolver = new(
            engine,
            new UnreachableDnssecValidator(),
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new() { EnableRecursion = true, EnableDnssecValidation = false }
            ),
            localNetworkGuard: guard
        );
        DnsQueryContext context = new(
            new DnsMessage
            {
                RecursionDesired = true,
                Questions =
                [
                    new DnsQuestion(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet),
                ],
            },
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            DateTimeOffset.UtcNow
        );

        DnsQueryResolution result = await resolver.TryResolveAsync(context);
        Assert.True(result.IsHandled);
        Assert.Equal(DnsResponseCodeEnum.NoError, result.Response.ResponseCode);
        Assert.Equal(DnsAnswerSourceEnum.Recursive, context.Outcome.AnswerSource);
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
}
