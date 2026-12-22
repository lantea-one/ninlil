using System.Net;
using Ninlil.Common.Serializer.Model;

// Define our namespace.
namespace Ninlil.Common.Serializer.Tests.Model;

/// <summary>
///     These tests parse and format <see cref="NetworkAclModel" /> rules: allowed addresses, the
///     <c>!</c> deny prefix and the <c>false</c> remove value, on top of
///     <see cref="NetworkAddressModel" />.
/// </summary>
public class NetworkAclModelTests
{
    /// <summary>
    ///     An unprefixed network becomes an allow rule with the supplied address and prefix.
    /// </summary>
    [Fact]
    public void Parses_PlainAddress_AsAllow()
    {
        var model = new NetworkAclModel("10.0.0.0/24");

        Assert.True(model.Allow);
        Assert.False(model.Deny);
        Assert.False(model.Remove);
        Assert.Equal(IPAddress.Parse("10.0.0.0"), model.Address.IpAddress);
        Assert.Equal(24, model.Address.CidrMask);
    }

    /// <summary>
    ///     The exclamation mark selects the deny flag and leaves a parsed host address.
    /// </summary>
    [Fact]
    public void Parses_DenyPrefixedAddress()
    {
        var model = new NetworkAclModel("!192.168.1.1");

        Assert.False(model.Allow);
        Assert.True(model.Deny);
        Assert.False(model.Remove);
        Assert.Equal(IPAddress.Parse("192.168.1.1"), model.Address.IpAddress);
    }

    /// <summary>
    ///     The false sentinel is valid without an address and sets only the remove flag.
    /// </summary>
    [Fact]
    public void Parses_FalseSentinel_AsRemove()
    {
        var model = new NetworkAclModel("false");

        Assert.True(model.Remove);
        Assert.False(model.Allow);
        Assert.False(model.Deny);
        Assert.Null(model.Address);
        Assert.True(model.IsValid());
    }

    /// <summary>
    ///     The remove rule writes the literal required to parse it again.
    /// </summary>
    [Fact]
    public void ToString_Remove_IsFalseLiteral()
    {
        var model = new NetworkAclModel("false");

        Assert.Equal("false", model.ToString());
    }

    /// <summary>
    ///     Formatting a deny rule retains the marker and CIDR suffix.
    /// </summary>
    [Fact]
    public void ToString_Deny_IncludesPrefix()
    {
        var model = new NetworkAclModel("!10.0.0.0/24");

        Assert.Equal("!10.0.0.0/24", model.ToString());
    }

    /// <summary>
    ///     Formatting an allow rule writes the bare network without a marker.
    /// </summary>
    [Fact]
    public void ToString_Allow_HasNoPrefix()
    {
        var model = new NetworkAclModel("10.0.0.0/24");

        Assert.Equal("10.0.0.0/24", model.ToString());
    }

    /// <summary>
    ///     Formatting can drop the deny marker or the prefix independently.
    /// </summary>
    [Fact]
    public void ToString_CanSelectivelyOmitComponents()
    {
        var model = new NetworkAclModel("!10.0.0.0/24");

        Assert.Equal("10.0.0.0/24", model.ToString(false, true, true));
        Assert.Equal("!10.0.0.0", model.ToString(true, true, false));
    }

    /// <summary>
    ///     An empty rule is invalid when it has neither a network nor a removal sentinel.
    /// </summary>
    [Fact]
    public void IsValid_EmptyModel_IsFalse()
    {
        var model = new NetworkAclModel();

        Assert.False(model.IsValid());
    }

    /// <summary>
    ///     A malformed deny token returns false and leaves no rule.
    /// </summary>
    [Fact]
    public void TryParse_MalformedInput_ReturnsFalse()
    {
        bool success = StructuredStringModel.TryParse("!!not-valid", out NetworkAclModel model);

        Assert.False(success);
        Assert.Null(model);
    }

    /// <summary>
    ///     An IPv6 deny rule preserves its action, address and prefix when reparsed.
    /// </summary>
    [Fact]
    public void RoundTrips_ThroughToStringAndBack()
    {
        var model = new NetworkAclModel("!2001:db8::/32");

        var reparsed = new NetworkAclModel(model.ToString());

        Assert.Equal(model.Deny, reparsed.Deny);
        Assert.Equal(model.Address.IpAddress, reparsed.Address.IpAddress);
        Assert.Equal(model.Address.CidrMask, reparsed.Address.CidrMask);
    }
}
