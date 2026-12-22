using System.Net;
using Ninlil.Dhcp.Server.Core.Network;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Tests;

/// <summary>
///     This test class covers the prefix arithmetic of <see cref="Dhcpv6NetworkHelper" /> that the
///     delegated-prefix allocation relies on: alignment and overlap. It is pure and uses no host.
/// </summary>
public sealed class Dhcpv6NetworkHelperTests
{
    /// <summary>
    ///     A prefix is aligned only when all bits beyond the supplied length are clear,
    ///     including at partial-byte boundaries.
    /// </summary>
    /// <param name="prefix">The IPv6 address offered as the prefix base.</param>
    /// <param name="prefixLength">The number of bits that belong to the prefix.</param>
    /// <param name="expected">Whether the address marks an aligned block.</param>
    [Theory]
    [InlineData("2001:db8:0:1::", 56, false)]
    [InlineData("2001:db8:0:100::", 56, true)]
    [InlineData("2001:db8::", 48, true)]
    [InlineData("2001:db8:0:10::", 60, true)]
    [InlineData("2001:db8:0:10::", 52, false)]
    public void IsAlignedPrefix_ChecksThatNoHostBitsAreSet(
        string prefix,
        int prefixLength,
        bool expected
    ) =>
        Assert.Equal(
            expected,
            Dhcpv6NetworkHelper.IsAlignedPrefix(IPAddress.Parse(prefix), prefixLength)
        );

    /// <summary>
    ///     Overlap is symmetric for nested prefixes and distinguishes disjoint ranges at equal
    ///     or unequal lengths.
    /// </summary>
    /// <param name="first">The first prefix base address.</param>
    /// <param name="firstLength">The first prefix length in bits.</param>
    /// <param name="second">The second prefix base address.</param>
    /// <param name="secondLength">The second prefix length in bits.</param>
    /// <param name="expected">Whether both ranges contain at least one address in common.</param>
    [Theory]
    [InlineData("2001:db8::", 52, "2001:db8:0:100::", 56, true)] // nested
    [InlineData("2001:db8:0:100::", 56, "2001:db8::", 52, true)] // nested, other order
    [InlineData("2001:db8::", 56, "2001:db8::", 56, true)] // equal
    [InlineData("2001:db8::", 56, "2001:db8:0:100::", 56, false)] // disjoint, same length
    [InlineData("2001:db8::", 52, "2001:db8:0:1000::", 56, false)] // disjoint, different length
    public void PrefixesOverlap_TreatsEqualAndNestedPrefixesAsOverlapping(
        string first,
        int firstLength,
        string second,
        int secondLength,
        bool expected
    ) =>
        Assert.Equal(
            expected,
            Dhcpv6NetworkHelper.PrefixesOverlap(
                IPAddress.Parse(first),
                firstLength,
                IPAddress.Parse(second),
                secondLength
            )
        );
}
