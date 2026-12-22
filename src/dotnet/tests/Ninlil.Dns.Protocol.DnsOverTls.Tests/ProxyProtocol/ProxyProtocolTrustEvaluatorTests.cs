using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Protocol.DnsOverTls.ProxyProtocol;

// Define our namespace.
namespace Ninlil.Dns.Protocol.DnsOverTls.Tests.ProxyProtocol;

/// <summary>
///     This class tests <see cref="ProxyProtocolTrustEvaluator" />: parsing the allowlist and
///     matching a peer address against it, including the IPv4-mapped IPv6 addresses a dual-stack
///     socket reports.
/// </summary>
public sealed class ProxyProtocolTrustEvaluatorTests
{
    /// <summary>
    ///     Keeps valid individual proxy addresses when the configuration also contains malformed text.
    /// </summary>
    [Fact]
    public void ParseKnownSources_SkipsAMalformedAddressButKeepsTheValidOnes()
    {
        ProxyProtocolOptions options = new()
        {
            KnownProxies = ["203.0.113.10", "not-an-ip-address"],
        };

        ProxyProtocolTrustEvaluator.ParseKnownSources(
            options,
            NullLogger.Instance,
            out List<IPAddress> knownAddresses,
            out List<IPNetwork> knownNetworks
        );

        Assert.Single(knownAddresses);
        Assert.Equal(IPAddress.Parse("203.0.113.10"), knownAddresses[0]);
        Assert.Empty(knownNetworks);
    }

    /// <summary>
    ///     Keeps valid proxy networks when the configuration also contains an invalid network.
    /// </summary>
    [Fact]
    public void ParseKnownSources_SkipsAMalformedNetworkButKeepsTheValidOnes()
    {
        ProxyProtocolOptions options = new()
        {
            KnownNetworks = ["10.0.0.0/24", "not-a-cidr-network"],
        };

        ProxyProtocolTrustEvaluator.ParseKnownSources(
            options,
            NullLogger.Instance,
            out List<IPAddress> knownAddresses,
            out List<IPNetwork> knownNetworks
        );

        Assert.Empty(knownAddresses);
        Assert.Single(knownNetworks);
        Assert.Equal(IPNetwork.Parse("10.0.0.0/24"), knownNetworks[0]);
    }

    /// <summary>Trusts an address explicitly listed as a proxy source.</summary>
    [Fact]
    public void IsKnownSource_AnExactlyListedAddress_IsTrusted()
    {
        bool result = ProxyProtocolTrustEvaluator.IsKnownSource(
            IPAddress.Parse("203.0.113.10"),
            [IPAddress.Parse("203.0.113.10")],
            []
        );

        Assert.True(result);
    }

    /// <summary>Trusts an address that falls inside an allowed proxy subnet.</summary>
    [Fact]
    public void IsKnownSource_AnAddressInsideAKnownNetwork_IsTrusted()
    {
        bool result = ProxyProtocolTrustEvaluator.IsKnownSource(
            IPAddress.Parse("10.0.0.42"),
            [],
            [IPNetwork.Parse("10.0.0.0/24")]
        );

        Assert.True(result);
    }

    /// <summary>
    ///     Withholds trust when neither the individual entries nor the networks match the peer.
    /// </summary>
    [Fact]
    public void IsKnownSource_AnAddressMatchingNeitherList_IsNotTrusted()
    {
        bool result = ProxyProtocolTrustEvaluator.IsKnownSource(
            IPAddress.Parse("198.51.100.1"),
            [IPAddress.Parse("203.0.113.10")],
            [IPNetwork.Parse("10.0.0.0/24")]
        );

        Assert.False(result);
    }

    /// <summary>Matches an IPv4-mapped address to a configured IPv4 source address.</summary>
    [Fact]
    public void IsKnownSource_AnIpv4MappedToIpv6Address_MatchesItsPlainIpv4Entry()
    {
        // On a dual-stack socket an IPv4 peer arrives as ::ffff:a.b.c.d; an entry in plain IPv4
        // form must still match.
        bool result = ProxyProtocolTrustEvaluator.IsKnownSource(
            IPAddress.Parse("::ffff:203.0.113.10"),
            [IPAddress.Parse("203.0.113.10")],
            []
        );

        Assert.True(result);
    }

    /// <summary>Matches an IPv4-mapped address to a configured IPv4 subnet.</summary>
    [Fact]
    public void IsKnownSource_AnIpv4MappedToIpv6Address_MatchesItsPlainIpv4Network()
    {
        bool result = ProxyProtocolTrustEvaluator.IsKnownSource(
            IPAddress.Parse("::ffff:10.0.0.42"),
            [],
            [IPNetwork.Parse("10.0.0.0/24")]
        );

        Assert.True(result);
    }
}
