using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Extension;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Core.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests;

/// <summary>Exercises local resolution with ordered in-memory sources and checks empty-zone replies on decoded queries.</summary>
public class LocalNetworkGuardTests
{
    /// <summary>A literal dot inside a wire label must not introduce another zone boundary.</summary>
    [Fact]
    public void Qualify_EmbeddedDot_PreservesSingleLabel()
    {
        DnsName host = new(["a.b"u8.ToArray()]);
        DnsName key = LocalHostNameLookup.Qualify(host, DnsName.Parse("lan"));
        Assert.Equal(2, key.Labels.Count);
        Assert.Equal(host.Labels[0], key.Labels[0]);
    }

    /// <summary>Qualification counts the shared root octet once at the RFC 1035 wire limit.</summary>
    [Fact]
    public void Qualify_MaximumSize_RejectsOnlyOverflow()
    {
        byte[] label = new byte[63];
        DnsName domain = new([label, label, label]);
        Assert.Equal(
            DnsName.MaximumWireLength,
            LocalHostNameLookup.Qualify(new([new byte[61]]), domain).WireLength
        );
        Assert.Null(LocalHostNameLookup.Qualify(new([new byte[62]]), domain));
    }

    /// <summary>A higher-priority source owns the name even if a lower-priority source has the requested type.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TryResolveAsync_KnownName_UsesFirstSourceEvenWhenUnknownNamesCanLeave(
        bool keepLocal
    )
    {
        Source dhcp = new(LocalHostNameSourceOrder.DhcpRegisteredNames, 20);
        Source hosts = new(LocalHostNameSourceOrder.HostsFiles, 21);
        LocalNetworkGuard guard = new(
            new StaticOptionsMonitor<DnsHygieneOptions>(
                new() { KeepSingleLabelNamesLocal = keepLocal }
            ),
            [hosts, dhcp]
        );
        DnsQueryContext context = Query("nas", DnsResourceRecordTypeEnum.A);
        using CancellationTokenSource cancellation = new();
        DnsQueryResolution result = await guard.TryResolveAsync(context, cancellation.Token);
        Assert.True(result.IsHandled);
        Assert.False(result.Response.IsAuthoritativeAnswer);
        Assert.Equal(DnsResponseCodeEnum.NoError, result.Response.ResponseCode);
        DnsResourceRecord address = Assert.Single(result.Response.Answers);
        Assert.Equal(DnsName.Parse("nas"), address.Name);
        Assert.Equal(IPAddress.Parse("192.168.1.20"), new IPAddress(address.Data));
        Assert.Equal(120u, address.TimeToLive);
        Assert.Equal(DnsAnswerSourceEnum.Authoritative, context.Outcome.AnswerSource);
        Assert.Null(context.Outcome.Upstream);
        Assert.Equal(context.RemoteAddress, dhcp.Client);
        Assert.Equal(cancellation.Token, dhcp.Token);

        DnsQueryResolution empty = await guard.TryResolveAsync(
            Query("nas", DnsResourceRecordTypeEnum.Aaaa)
        );
        Assert.Equal(DnsResponseCodeEnum.NoError, empty.Response.ResponseCode);
        Assert.Empty(empty.Response.Answers);
        Assert.Empty(empty.Response.AuthorityRecords);
        Assert.Equal(0, hosts.Calls);

        DnsQueryResolution unknown = await guard.TryResolveAsync(
            Query("foo", DnsResourceRecordTypeEnum.A)
        );
        Assert.Equal(keepLocal, unknown.IsHandled);
        Assert.Equal(1, hosts.Calls);
        if (keepLocal)
        {
            Assert.Equal(DnsResponseCodeEnum.NxDomain, unknown.Response.ResponseCode);
            Assert.False(unknown.Response.IsAuthoritativeAnswer);
            Assert.Empty(unknown.Response.AuthorityRecords);
        }
    }

    /// <summary>Configuration reloads affect the next query and do not require a new resolver.</summary>
    [Fact]
    public async Task TryResolveAsync_ReloadingSettings_ChangesOnlyTheSelectedRule()
    {
        IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        using ServiceProvider services = new ServiceCollection()
            .AddNinlilDnsServerCore(config)
            .BuildServiceProvider();
        LocalNetworkGuard guard = services.GetRequiredService<LocalNetworkGuard>();
        DnsQueryContext reverse = Query("2.10.in-addr.arpa", DnsResourceRecordTypeEnum.Ptr);
        DnsQueryContext bare = Query("nas", DnsResourceRecordTypeEnum.A);
        Assert.True((await guard.TryResolveAsync(reverse)).IsHandled);
        Assert.True((await guard.TryResolveAsync(bare)).IsHandled);
        config["DnsServer:Hygiene:AnswerPrivateReverseLocally"] = "false";
        config.Reload();
        Assert.False((await guard.TryResolveAsync(reverse)).IsHandled);
        Assert.True((await guard.TryResolveAsync(bare)).IsHandled);
        config["DnsServer:Hygiene:KeepSingleLabelNamesLocal"] = "false";
        config.Reload();
        Assert.False((await guard.TryResolveAsync(bare)).IsHandled);
    }

    /// <summary>Reverse name errors name the enclosing zone and keep client flags without claiming validation.</summary>
    [Theory]
    [InlineData("5.168.192.in-addr.arpa", "168.192.in-addr.arpa")]
    [InlineData("A.B.d.f.ip6.arpa", "d.f.ip6.arpa")]
    public async Task TryResolveAsync_ReverseName_ReturnsAuthoritativeDenial(
        string text,
        string zone
    )
    {
        DnsQueryContext query = Query(text, DnsResourceRecordTypeEnum.Ptr);
        query.Request.Edns = new DnsEdnsOptions(0, 4096, true, []);
        DnsMessage reply = (await LocalNetworkGuard.Default.TryResolveAsync(query)).Response;
        Assert.Equal(DnsResponseCodeEnum.NxDomain, reply.ResponseCode);
        Assert.Equal(query.Request.Id, reply.Id);
        Assert.True(
            reply.IsResponse
                && reply.IsAuthoritativeAnswer
                && reply.RecursionAvailable
                && reply.RecursionDesired
        );
        Assert.True(reply.CheckingDisabled);
        Assert.False(reply.AuthenticData);
        Assert.True(reply.Edns.DnssecOk);
        Assert.Equal(query.Request.Questions, reply.Questions);
        Assert.Empty(reply.Answers);
        DnsResourceRecord record = Assert.Single(reply.AuthorityRecords);
        Assert.Equal(DnsName.Parse(zone), record.Name);
        SoaRecordData soa = Assert.IsType<SoaRecordData>(
            DnsRecordDataCodecRegistry.Decode(record.Type, record.Data)
        );
        Assert.Equal(record.Name, soa.PrimaryNameServer);
        Assert.Equal(DnsName.Parse("nobody.invalid"), soa.ResponsiblePersonMailbox);
        Assert.Equal(record.TimeToLive, soa.MinimumTtlSeconds);
    }

    /// <summary>The empty zone itself exists and has both SOA and NS data (RFC 6303 §3).</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.Soa)]
    [InlineData(DnsResourceRecordTypeEnum.NS)]
    [InlineData(DnsResourceRecordTypeEnum.Ptr)]
    public async Task TryResolveAsync_ZoneApex_ReturnsDataOrNoData(DnsResourceRecordTypeEnum type)
    {
        DnsMessage reply = (
            await LocalNetworkGuard.Default.TryResolveAsync(Query("10.in-addr.arpa", type))
        ).Response;
        Assert.Equal(DnsResponseCodeEnum.NoError, reply.ResponseCode);
        Assert.True(reply.IsAuthoritativeAnswer);
        if (type == DnsResourceRecordTypeEnum.Ptr)
        {
            Assert.Empty(reply.Answers);
            Assert.Equal(DnsResourceRecordTypeEnum.Soa, Assert.Single(reply.AuthorityRecords).Type);
        }
        else
            Assert.Equal(type, Assert.Single(reply.Answers).Type);
    }

    /// <summary>Checks range boundaries on wire data, including IPv4 carried in AAAA answers.</summary>
    [Theory]
    [InlineData("0.1.2.3", true)]
    [InlineData("10.255.255.255", true)]
    [InlineData("100.63.255.255", false)]
    [InlineData("100.64.0.0", true)]
    [InlineData("100.127.255.255", true)]
    [InlineData("100.128.0.0", false)]
    [InlineData("127.0.0.2", true)]
    [InlineData("169.254.5.6", true)]
    [InlineData("172.15.255.255", false)]
    [InlineData("172.16.0.0", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("172.32.0.0", false)]
    [InlineData("192.168.0.0", true)]
    [InlineData("::1", true)]
    [InlineData("::2", false)]
    [InlineData("::ffff:127.0.0.1", true)]
    [InlineData("::ffff:93.184.215.14", false)]
    [InlineData("fc00::", true)]
    [InlineData("fdff::1", true)]
    [InlineData("fe7f::1", false)]
    [InlineData("fe80::", true)]
    [InlineData("febf::1", true)]
    [InlineData("fec0::", false)]
    public void FilterUpstreamAnswer_AddressAtBoundary_ChangesOnlyLocalReplies(
        string address,
        bool local
    )
    {
        LocalNetworkGuard guard = new(
            new StaticOptionsMonitor<DnsHygieneOptions>(
                new()
                {
                    RebindProtection = true,
                    RebindProtectionExemptDomains = ["safe.example", "."],
                }
            ),
            []
        );
        byte[] data = IPAddress.Parse(address).GetAddressBytes();
        DnsResourceRecordTypeEnum type =
            data.Length == 4 ? DnsResourceRecordTypeEnum.A : DnsResourceRecordTypeEnum.Aaaa;
        DnsQueryContext query = Query("unsafe.example", type);
        DnsMessage original = new()
        {
            Answers = [new(query.Request.Questions[0].Name, type, DnsClassEnum.Internet, 60, data)],
        };
        DnsMessage reply = guard.FilterUpstreamAnswer(query, original);
        Assert.Single(original.Answers);
        if (local)
        {
            Assert.Empty(reply.Answers);
            Assert.Equal(DnsBlockKindEnum.Rebind, query.Outcome.BlockKind);
        }
        else
        {
            Assert.Same(original, reply);
            Assert.Null(query.Outcome.BlockKind);
        }
    }

    /// <summary>A signature covers every record of its type at its owner. Other signatures remain valid.</summary>
    [Fact]
    public void FilterUpstreamAnswer_MixedSignedSets_RemovesOnlyInvalidSignaturesFromClientCopy()
    {
        LocalNetworkGuard guard = new(
            new StaticOptionsMonitor<DnsHygieneOptions>(new() { RebindProtection = true }),
            []
        );
        DnsQueryContext query = Query("mixed.example", DnsResourceRecordTypeEnum.A);
        DnsName name = query.Request.Questions[0].Name;
        DnsResourceRecord valid = new(
            name,
            DnsResourceRecordTypeEnum.RrSig,
            DnsClassEnum.Internet,
            60,
            [0, 28]
        );
        DnsResourceRecord other = new(
            DnsName.Parse("other.example"),
            DnsResourceRecordTypeEnum.RrSig,
            DnsClassEnum.Internet,
            60,
            [0, 1]
        );
        DnsMessage original = new()
        {
            AuthenticData = true,
            Answers =
            [
                new(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet, 60, [10, 0, 0, 1]),
                new(name, DnsResourceRecordTypeEnum.RrSig, DnsClassEnum.Internet, 60, [0, 1]),
                valid,
                other,
            ],
        };
        DnsMessage reply = guard.FilterUpstreamAnswer(query, original);
        Assert.False(reply.AuthenticData);
        Assert.Equal([valid, other], reply.Answers);
        Assert.True(original.AuthenticData);
        Assert.Equal(4, original.Answers.Count);
    }

    private static DnsQueryContext Query(string text, DnsResourceRecordTypeEnum type) =>
        new(
            new DnsMessage
            {
                Id = 123,
                RecursionDesired = true,
                CheckingDisabled = true,
                Questions = [new DnsQuestion(DnsName.Parse(text), type, DnsClassEnum.Internet)],
            },
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            DateTimeOffset.UtcNow
        );

    /// <summary>Knows one IPv4 host whose qualified record needs a single-label owner.</summary>
    private sealed class Source(int order, byte last) : ILocalHostNameSource
    {
        /// <inheritdoc/>
        public int Order => order;

        /// <summary>Number of lookups received.</summary>
        public int Calls { get; private set; }

        /// <summary>Client passed to the latest lookup.</summary>
        public IPAddress Client { get; private set; }

        /// <summary>Cancellation token passed to the latest lookup.</summary>
        public CancellationToken Token { get; private set; }

        /// <inheritdoc/>
        public ValueTask<LocalHostNameAnswer> FindAsync(
            DnsName name,
            DnsResourceRecordTypeEnum type,
            IPAddress client,
            CancellationToken stoppingToken
        )
        {
            Calls++;
            Client = client;
            Token = stoppingToken;
            if (name != DnsName.Parse("nas"))
                return ValueTask.FromResult(LocalHostNameAnswer.NotFound);
            DnsResourceRecord address = new(
                DnsName.Parse("nas.lan"),
                DnsResourceRecordTypeEnum.A,
                DnsClassEnum.Internet,
                120,
                [192, 168, 1, last]
            );
            return ValueTask.FromResult(
                new LocalHostNameAnswer(
                    true,
                    type == address.Type ? [address] : [],
                    DnsAnswerSourceEnum.Authoritative
                )
            );
        }
    }
}
