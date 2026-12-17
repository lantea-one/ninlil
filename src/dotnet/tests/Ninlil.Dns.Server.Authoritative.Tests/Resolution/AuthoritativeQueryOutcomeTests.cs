using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Authoritative.Resolution;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Resolution;

/// <summary>
///     Queries a primary zone in an in-process host to verify attribution of positive and
///     negative answers from the authoritative resolver.
/// </summary>
public sealed class AuthoritativeQueryOutcomeTests
{
    /// <summary>
    ///     A hosted answer identifies the authoritative resolver, including NXDOMAIN.
    /// </summary>
    [Theory]
    [InlineData("www.example.test", DnsResponseCodeEnum.NoError)]
    [InlineData("missing.example.test", DnsResponseCodeEnum.NxDomain)]
    public async Task TryResolveAsync_HostedName_RecordsAuthoritativeSource(
        string name,
        DnsResponseCodeEnum expectedCode
    )
    {
        await using AuthoritativeTestZoneHost host = await AuthoritativeTestZoneHost.CreateAsync();
        await host.AddZoneAsync("example.test", [TestRecord.A("www.example.test", "192.0.2.1")]);
        await host.StartAsync();

        AuthoritativeQueryResolver resolver = host
            .Services.GetServices<IDnsQueryResolver>()
            .OfType<AuthoritativeQueryResolver>()
            .Single();
        DnsQueryContext context = new(
            new DnsMessage
            {
                Questions =
                [
                    new DnsQuestion(
                        DnsName.Parse(name),
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet
                    ),
                ],
            },
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            DateTimeOffset.UtcNow
        );

        DnsQueryResolution resolution = await resolver.TryResolveAsync(context);

        Assert.True(resolution.IsHandled);
        Assert.Equal(expectedCode, resolution.Response.ResponseCode);
        Assert.Equal(DnsAnswerSourceEnum.Authoritative, context.Outcome.AnswerSource);
        Assert.Null(context.Outcome.Upstream);
    }
}
