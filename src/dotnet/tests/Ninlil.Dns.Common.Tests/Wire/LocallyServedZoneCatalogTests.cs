using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests.Wire;

/// <summary>Checks the built-in reverse and special-use zones against parsed wire names in memory.</summary>
public class LocallyServedZoneCatalogTests
{
    /// <summary>Lookups include the zone apex and its descendants and respect whole DNS labels.</summary>
    [Theory]
    [InlineData("5.1.168.192.in-addr.arpa", true, false)]
    [InlineData("168.192.IN-ADDR.ARPA.", true, false)]
    [InlineData("8.8.8.8.in-addr.arpa", false, false)]
    [InlineData("110.in-addr.arpa", false, false)]
    [InlineData("in-addr.arpa", false, false)]
    [InlineData("15.172.in-addr.arpa", false, false)]
    [InlineData("16.172.in-addr.arpa", true, false)]
    [InlineData("31.172.in-addr.arpa", true, false)]
    [InlineData("32.172.in-addr.arpa", false, false)]
    [InlineData("63.100.in-addr.arpa", false, false)]
    [InlineData("64.100.in-addr.arpa", true, false)]
    [InlineData("127.100.in-addr.arpa", true, false)]
    [InlineData("128.100.in-addr.arpa", false, false)]
    [InlineData("0.D.F.IP6.ARPA", true, false)]
    [InlineData("resolver.arpa", false, true)]
    [InlineData("_dns.resolver.arpa", false, true)]
    [InlineData("example.service.arpa", false, true)]
    [InlineData("home.arpa", false, true)]
    [InlineData("nas.internal.", false, true)]
    [InlineData("notinternal", false, false)]
    [InlineData("home.arpa.example", false, false)]
    [InlineData(".", false, false)]
    public void Lookup_AtZoneBoundaries_DistinguishesReverseAndSpecialUseNames(
        string text,
        bool reverse,
        bool special
    )
    {
        DnsName name = DnsName.Parse(text);
        Assert.Equal(reverse, LocallyServedZoneCatalog.CoversReverseZone(name));
        Assert.Equal(special, LocallyServedZoneCatalog.IsSpecialUseName(name));
    }
}
