using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Nftables.Tests;

/// <summary>Checks exact-name routing with a recording writer and no kernel privileges.</summary>
public sealed class NftablesSubscriberTests
{
    /// <summary>Records every requested netlink operation, including duplicates.</summary>
    private sealed class RecordingWriter : INftablesSetWriter
    {
        /// <summary>The set and address pairs the subscriber submitted.</summary>
        public List<(NftablesTarget Target, IPAddress Address)> Adds { get; } = [];

        /// <inheritdoc />
        public void Add(NftablesTarget target, IPAddress address) => Adds.Add((target, address));
    }

    private static NftablesOptions Settings() =>
        new()
        {
            Enable = true,
            Rules =
            [
                new NftablesRule
                {
                    Domain = "router.example",
                    Table = "routes",
                    IPv4Set = "v4",
                    IPv6Set = "v6",
                },
            ],
        };

    private static DnsQueryAnsweredEvent Answer(params string[] addresses) =>
        new(
            DateTimeOffset.UtcNow,
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            "Router.Example.",
            DnsResourceRecordTypeEnum.A,
            DnsResponseCodeEnum.NoError,
            addresses.Length
        )
        {
            LocalAnswerAddresses = addresses.Select(IPAddress.Parse).ToArray(),
        };

    /// <summary>A matching answer reaches exactly one set even with query logging disabled.</summary>
    [Fact]
    public async Task HandleAsync_ConfiguredDomain_AddsOneSetElement()
    {
        RecordingWriter writer = new();
        NftablesSubscriber subscriber = new(Settings(), writer);
        await subscriber.HandleAsync(Answer("192.0.2.42"), CancellationToken.None);
        var add = Assert.Single(writer.Adds);
        Assert.Equal(new NftablesTarget("inet", "routes", "v4"), add.Target);
        Assert.Equal(IPAddress.Parse("192.0.2.42"), add.Address);
    }

    /// <summary>Matching ignores case and the final root dot but respects label boundaries.</summary>
    [Fact]
    public async Task HandleAsync_DuplicateRulesAndTwoFamilies_RoutesEachKeyOnce()
    {
        NftablesOptions options = Settings();
        options.Rules =
        [
            options.Rules[0],
            new NftablesRule
            {
                Domain = "Router.Example.",
                Table = "routes",
                IPv4Set = "v4",
            },
        ];
        RecordingWriter writer = new();
        NftablesSubscriber subscriber = new(options, writer);
        Assert.True(subscriber.ShouldCapture(DnsName.Parse("ROUTER.example")));
        Assert.False(subscriber.ShouldCapture(DnsName.Parse("sub.router.example")));
        await subscriber.HandleAsync(
            Answer("192.0.2.2", "2001:db8::2") with
            {
                QueriedName = "router.example",
            },
            CancellationToken.None
        );
        Assert.Equal(2, writer.Adds.Count);
        Assert.Contains(
            (new NftablesTarget("inet", "routes", "v4"), IPAddress.Parse("192.0.2.2")),
            writer.Adds
        );
        Assert.Contains(
            (new NftablesTarget("inet", "routes", "v6"), IPAddress.Parse("2001:db8::2")),
            writer.Adds
        );
    }

    /// <summary>Query log text, failed answers and unrelated names cannot populate sets.</summary>
    [Fact]
    public async Task HandleAsync_NoEligibleLocalAddress_DoesNotWrite()
    {
        NftablesOptions options = Settings();
        options.Rules[0].IPv4Set = null;
        RecordingWriter writer = new();
        NftablesSubscriber subscriber = new(options, writer);
        DnsQueryAnsweredEvent answer = Answer("2001:db8::2");
        await subscriber.HandleAsync(Answer("192.0.2.2"), CancellationToken.None);
        await subscriber.HandleAsync(
            Answer() with
            {
                AnswerSummary = "AAAA 2001:db8::1",
            },
            CancellationToken.None
        );
        await subscriber.HandleAsync(
            answer with
            {
                QueriedName = "sub.router.example.",
            },
            CancellationToken.None
        );
        await subscriber.HandleAsync(
            answer with
            {
                AnswerSource = DnsAnswerSourceEnum.Blocked,
            },
            CancellationToken.None
        );
        await subscriber.HandleAsync(
            answer with
            {
                ResponseCode = DnsResponseCodeEnum.ServerFailure,
            },
            CancellationToken.None
        );
        Assert.Empty(writer.Adds);
    }
}
