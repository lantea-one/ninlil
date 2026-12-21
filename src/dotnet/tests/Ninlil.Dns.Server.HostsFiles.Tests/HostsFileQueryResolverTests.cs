using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles.Tests;

/// <summary>Queries a fixed hosts table through the multi-label resolver and the ordered single-label guard.</summary>
public sealed class HostsFileQueryResolverTests
{
    /// <summary>The local record keeps the question as owner and uses the hosts table TTL.</summary>
    [Fact]
    public async Task TryResolve_ForANameInAHostsFile_ReturnsItsAddress()
    {
        HostsFileQueryResolver resolver = new(new Provider());
        var result = await resolver.TryResolveAsync(
            Query("NAS.example", DnsResourceRecordTypeEnum.A)
        );
        Assert.True(result.IsHandled);
        DnsResourceRecord record = Assert.Single(result.Response.Answers);
        Assert.Equal(IPAddress.Parse("10.0.0.7"), new IPAddress(record.Data));
        Assert.Equal(DnsName.Parse("NAS.example"), record.Name);
        Assert.Equal(120u, record.TimeToLive);
    }

    /// <summary>IPv6 lookup returns all matching addresses from the table in insertion order.</summary>
    [Fact]
    public async Task TryResolve_ForAnIpv6Name_ReturnsEveryIpv6Address()
    {
        var resolver = new HostsFileQueryResolver(new Provider());
        var result = await resolver.TryResolveAsync(
            Query("nas6.example", DnsResourceRecordTypeEnum.Aaaa)
        );
        Assert.True(result.IsHandled);
        Assert.Equal(
            new[] { IPAddress.Parse("2001:db8::1"), IPAddress.Parse("2001:db8::2") },
            result.Response.Answers.Select(record => new IPAddress(record.Data))
        );
    }

    /// <summary>Unowned names, bare names and unrelated record types continue through the dispatcher.</summary>
    [Theory]
    [InlineData("other.example", DnsResourceRecordTypeEnum.A)]
    [InlineData("nas", DnsResourceRecordTypeEnum.A)]
    [InlineData("nas.example", DnsResourceRecordTypeEnum.MX)]
    [InlineData("7.0.0.in-addr.arpa", DnsResourceRecordTypeEnum.Ptr)]
    [InlineData("007.0.0.10.in-addr.arpa", DnsResourceRecordTypeEnum.Ptr)]
    public async Task TryResolve_ForQuestionOutsideTable_ContinuesToNextResolver(
        string name,
        DnsResourceRecordTypeEnum type
    )
    {
        Assert.False(
            (
                await new HostsFileQueryResolver(new Provider()).TryResolveAsync(Query(name, type))
            ).IsHandled
        );
    }

    /// <summary>A local IPv4-only name owns its IPv6 address lookup even with no matching data.</summary>
    [Fact]
    public async Task TryResolve_ForMissingFamily_ReturnsNoData()
    {
        var result = await new HostsFileQueryResolver(new Provider()).TryResolveAsync(
            Query("nas.example", DnsResourceRecordTypeEnum.Aaaa)
        );
        Assert.True(result.IsHandled);
        Assert.Equal(DnsResponseCodeEnum.NoError, result.Response.ResponseCode);
        Assert.Empty(result.Response.Answers);
        Assert.Empty(result.Response.AuthorityRecords);
    }

    /// <summary>Both reverse trees return the first canonical name with the configured expansion.</summary>
    [Theory]
    [InlineData("7.0.0.10.IN-ADDR.ARPA", "example", "nas.example")]
    [InlineData("7.0.0.10.in-addr.arpa", "", "nas")]
    [InlineData(
        "1.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.0.8.B.D.0.1.0.0.2.IP6.ARPA",
        "example",
        "nas6.example"
    )]
    public async Task TryResolve_ReverseLookup_UsesFirstName(
        string owner,
        string domain,
        string expected
    )
    {
        var resolver = new HostsFileQueryResolver(new Provider(domain));
        var result = await resolver.TryResolveAsync(Query(owner, DnsResourceRecordTypeEnum.Ptr));
        Assert.True(result.IsHandled);
        var ptr = Assert.IsType<PtrRecordData>(
            new PtrRecordDataCodec().Read(Assert.Single(result.Response.Answers).Data)
        );
        Assert.Equal(DnsName.Parse(expected), ptr.Target);
    }

    /// <summary>The guard tries the real hosts source between DHCP and local domain even with unordered registrations.</summary>
    [Theory]
    [InlineData(0, "10.0.0.7")]
    [InlineData(LocalHostNameSourceOrder.DhcpRegisteredNames, "192.0.2.33")]
    [InlineData(LocalHostNameSourceOrder.LocalDomain, "10.0.0.7")]
    public async Task BareName_CompetingLocalSources_UsesPriority(int otherOrder, string expected)
    {
        HostsFileHostNameSource hosts = new(new Provider());
        ILocalHostNameSource[] sources =
            otherOrder == 0 ? [hosts] : [new OtherSource(otherOrder), hosts];
        LocalNetworkGuard guard = new(null, sources);
        var result = await guard.TryResolveAsync(Query("nas", DnsResourceRecordTypeEnum.A));
        Assert.Equal(
            IPAddress.Parse(expected),
            new IPAddress(Assert.Single(result.Response.Answers).Data)
        );
        if (otherOrder == LocalHostNameSourceOrder.LocalDomain)
        {
            var noData = await guard.TryResolveAsync(Query("nas", DnsResourceRecordTypeEnum.Aaaa));
            Assert.True(noData.IsHandled);
            Assert.Empty(noData.Response.Answers);
        }
    }

    /// <summary>Provides a distinct address at the DHCP or local-domain priority.</summary>
    private sealed class OtherSource(int order) : ILocalHostNameSource
    {
        /// <inheritdoc/>
        public int Order => order;

        /// <inheritdoc/>
        public ValueTask<LocalHostNameAnswer> FindAsync(
            DnsName name,
            DnsResourceRecordTypeEnum type,
            IPAddress client,
            CancellationToken stoppingToken
        ) =>
            ValueTask.FromResult(
                new LocalHostNameAnswer(
                    true,
                    [
                        new(
                            name,
                            type,
                            DnsClassEnum.Internet,
                            60,
                            IPAddress.Parse("192.0.2.33").GetAddressBytes()
                        ),
                    ]
                )
            );
    }

    private static DnsQueryContext Query(string name, DnsResourceRecordTypeEnum type) =>
        new(
            new DnsMessage
            {
                Id = 17,
                RecursionDesired = true,
                Questions = [new(DnsName.Parse(name), type, DnsClassEnum.Internet)],
            },
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            DateTimeOffset.UtcNow
        );

    /// <summary>Exposes one snapshot built in file order, with multiple names for the same address.</summary>
    private sealed class Provider(string domain = "example") : IHostsFileTableProvider
    {
        /// <inheritdoc/>
        public HostsFileTable Current { get; } =
            HostsFileTable.Create(
                [
                    new(IPAddress.Parse("10.0.0.7"), DnsName.Parse("nas")),
                    new(IPAddress.Parse("10.0.0.7"), DnsName.Parse("alias")),
                    new(IPAddress.Parse("2001:db8::1"), DnsName.Parse("nas6")),
                    new(IPAddress.Parse("2001:db8::2"), DnsName.Parse("nas6")),
                ],
                domain,
                120
            );
    }
}
