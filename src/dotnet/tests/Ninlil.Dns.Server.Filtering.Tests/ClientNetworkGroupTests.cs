using System.Net;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering.Tests;

/// <summary>Exercises the address-only group index built from a filter configuration snapshot.</summary>
public sealed class ClientNetworkGroupTests
{
    /// <summary>Network order and IPv4-mapped peers cannot change the most specific match.</summary>
    [Theory]
    [InlineData("192.0.2.10", 1)]
    [InlineData("::ffff:192.0.2.10", 1)]
    [InlineData("192.0.2.12", 2)]
    [InlineData("2001:db8:1::2", 3)]
    [InlineData("198.51.100.13", 0)]
    public void MatchNetwork_OverlappingGroups_SelectsLongestPrefixThenLowestId(
        string peer,
        int expected
    )
    {
        DnsFilterGroup Group(int n, string network) =>
            new(new Guid(n, 0, 0, new byte[8]), [new(network, null)], []);
        DnsFilterGroup[] groups =
        [
            Group(4, "192.0.0.0/16"),
            Group(5, "::ffff:192.0.2.0/120"),
            Group(2, "192.0.2.0/24"),
            Group(3, "2001:db8::/32"),
            Group(1, "192.0.2.10"),
        ];
        DnsFilterConfiguration config = new(
            groups,
            new DnsFilterGroup(Guid.NewGuid(), [new(null, peer)], []),
            groups.ToDictionary(g => g.Id),
            new Dictionary<Guid, Guid[]>(),
            new Dictionary<Guid, DnsFilterList>()
        );
        Assert.Equal(
            expected == 0 ? (Guid?)null : new Guid(expected, 0, 0, new byte[8]),
            config.MatchNetwork(IPAddress.Parse(peer))
        );
    }
}
