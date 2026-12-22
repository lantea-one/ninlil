using Ninlil.Dhcp.Common.OptionCatalog;

// Define our namespace.
namespace Ninlil.Dhcp.Common.Tests;

/// <summary>
///     This test class checks the invariants of <see cref="Dhcpv4OptionCatalog" /> and
///     <see cref="Dhcpv6OptionCatalog" /> that the admin console's value entry relies on: every
///     entry has a name and description, no tag or code repeats within a protocol, and the "use
///     this server's address" flag is set only on address-shaped or string options (and on at least one
///     option per protocol). It runs against the static catalogs in memory.
/// </summary>
public class DhcpOptionCatalogTests
{
    /// <summary>
    ///     Guards catalog coverage for configurable DHCPv4 options beyond the set named by the
    ///     protocol enum.
    /// </summary>
    [Fact]
    public void Dhcpv4Catalog_IsNotEmpty_AndExpandsWellBeyondTheOriginalEighteenMemberEnum()
    {
        // Dhcpv4OptionTagEnum names 18 tags (Pad and End included); the catalog is meant to
        // cover many more configurable options than that.
        Assert.True(
            Dhcpv4OptionCatalog.Entries.Count > 18,
            "The DHCPv4 catalog should expand well beyond the original 18-member enum."
        );
    }

    /// <summary>
    ///     Requires entries so the DHCPv6 catalog can present configurable options.
    /// </summary>
    [Fact]
    public void Dhcpv6Catalog_IsNotEmpty()
    {
        Assert.NotEmpty(Dhcpv6OptionCatalog.Entries);
    }

    /// <summary>
    ///     Requires a usable label and description for every option in either catalog.
    /// </summary>
    /// <param name="catalog">The complete option catalog for one DHCP protocol.</param>
    [Theory]
    [MemberData(nameof(BothCatalogs))]
    public void EveryEntry_HasANonEmptyNameAndDescription(
        IReadOnlyList<DhcpOptionCatalogEntry> catalog
    )
    {
        foreach (DhcpOptionCatalogEntry entry in catalog)
        {
            Assert.False(
                string.IsNullOrWhiteSpace(entry.Name),
                $"Option code {entry.Code} has an empty name."
            );
            Assert.False(
                string.IsNullOrWhiteSpace(entry.Description),
                $"Option code {entry.Code} has an empty description."
            );
        }
    }

    /// <summary>
    ///     Keeps numeric lookup unambiguous by requiring distinct codes within each protocol.
    /// </summary>
    /// <param name="catalog">The complete option catalog for one DHCP protocol.</param>
    [Theory]
    [MemberData(nameof(BothCatalogs))]
    public void NoTwoEntries_ShareTheSameCode(IReadOnlyList<DhcpOptionCatalogEntry> catalog)
    {
        List<int> codes = [.. catalog.Select(entry => entry.Code)];

        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    /// <summary>
    ///     Limits server-address substitution to options that can represent an address or its text
    ///     form.
    /// </summary>
    /// <param name="catalog">The complete option catalog for one DHCP protocol.</param>
    [Theory]
    [MemberData(nameof(BothCatalogs))]
    public void ServerAddressEligible_IsOnlyEverTrueForAnAddressOrStringTypedOption(
        IReadOnlyList<DhcpOptionCatalogEntry> catalog
    )
    {
        DhcpOptionValueTypeEnum[] addressTypes =
        [
            DhcpOptionValueTypeEnum.IPv4Address,
            DhcpOptionValueTypeEnum.IPv4AddressList,
            DhcpOptionValueTypeEnum.IPv6Address,
            DhcpOptionValueTypeEnum.IPv6AddressList,
            // A String option (TFTP Server Name) gets the address as dotted-quad text.
            DhcpOptionValueTypeEnum.String,
        ];

        foreach (
            DhcpOptionCatalogEntry entry in catalog.Where(entry => entry.IsServerAddressEligible)
        )
        {
            Assert.Contains(entry.ValueType, addressTypes);
        }
    }

    /// <summary>
    ///     Requires the DHCPv4 catalog to support server-address substitution for at least one
    ///     option.
    /// </summary>
    [Fact]
    public void Dhcpv4Catalog_ContainsAtLeastOneGenuineServerAddressEligibleEntry()
    {
        // The invariant above holds trivially if no entry sets the flag, so check that one does
        // (Domain Name Server, at least).
        Assert.Contains(Dhcpv4OptionCatalog.Entries, entry => entry.IsServerAddressEligible);
    }

    /// <summary>
    ///     Requires the DHCPv6 catalog to support server-address substitution for at least one
    ///     option.
    /// </summary>
    [Fact]
    public void Dhcpv6Catalog_ContainsAtLeastOneGenuineServerAddressEligibleEntry()
    {
        Assert.Contains(Dhcpv6OptionCatalog.Entries, entry => entry.IsServerAddressEligible);
    }

    /// <summary>
    ///     Keeps catalog codes representable by the DHCPv4 one-byte option tag.
    /// </summary>
    [Fact]
    public void Dhcpv4Catalog_TagsFall_WithinTheRealByteRange()
    {
        Assert.All(Dhcpv4OptionCatalog.Entries, entry => Assert.InRange(entry.Code, 0, 255));
    }

    /// <summary>
    ///     Keeps catalog codes representable by the DHCPv6 two-byte option code.
    /// </summary>
    [Fact]
    public void Dhcpv6Catalog_CodesFall_WithinTheRealUInt16Range()
    {
        Assert.All(Dhcpv6OptionCatalog.Entries, entry => Assert.InRange(entry.Code, 0, 65535));
    }

    /// <summary>This property supplies both catalogs to the theory-driven tests above.</summary>
    public static IEnumerable<object[]> BothCatalogs()
    {
        yield return [Dhcpv4OptionCatalog.Entries];
        yield return [Dhcpv6OptionCatalog.Entries];
    }

    /// <summary>
    ///     Keeps the TFTP server name suitable for inserting the server address as text.
    /// </summary>
    [Fact]
    public void Dhcpv4Catalog_TftpServerName_IsAServerAddressEligibleString()
    {
        DhcpOptionCatalogEntry entry = Assert.Single(
            Dhcpv4OptionCatalog.Entries,
            candidate => candidate.Code == 66
        );

        Assert.Equal(DhcpOptionValueTypeEnum.String, entry.ValueType);
        Assert.True(entry.IsServerAddressEligible);
    }

    /// <summary>
    ///     Keeps the TFTP server address option eligible for inserting a sequence of IPv4 octets.
    /// </summary>
    [Fact]
    public void Dhcpv4Catalog_TftpServerAddress_IsAnEligibleIPv4AddressList()
    {
        DhcpOptionCatalogEntry entry = Assert.Single(
            Dhcpv4OptionCatalog.Entries,
            candidate => candidate.Code == 150
        );

        Assert.Equal(DhcpOptionValueTypeEnum.IPv4AddressList, entry.ValueType);
        Assert.True(entry.IsServerAddressEligible);
    }

    /// <summary>
    ///     Keeps the domain search list distinct from options that can receive the server's IP
    ///     address.
    /// </summary>
    [Fact]
    public void Dhcpv6Catalog_DomainSearchList_IsADomainNameList()
    {
        DhcpOptionCatalogEntry entry = Assert.Single(
            Dhcpv6OptionCatalog.Entries,
            candidate => candidate.Code == 24
        );

        Assert.Equal(DhcpOptionValueTypeEnum.DomainNameList, entry.ValueType);
        Assert.False(entry.IsServerAddressEligible);
    }

    /// <summary>
    ///     Checks that a string-valued DHCPv4 option receives the UTF-8 bytes of the dotted IPv4
    ///     address.
    /// </summary>
    [Fact]
    public void Dhcpv4EncodeServerAddress_ForAStringOption_GivesTheAddressText()
    {
        byte[] value = Dhcpv4OptionCatalog.EncodeServerAddress(
            66,
            System.Net.IPAddress.Parse("192.0.2.1")
        );

        Assert.Equal("192.0.2.1"u8.ToArray(), value);
    }

    /// <summary>
    ///     Checks that known address options and unclassified tags receive the same four network
    ///     octets.
    /// </summary>
    /// <param name="tag">A DNS server, TFTP server address, or unclassified option tag.</param>
    [Theory]
    [InlineData((byte)6)]
    [InlineData((byte)150)]
    [InlineData((byte)200)]
    public void Dhcpv4EncodeServerAddress_ForAnAddressOrUnknownTag_GivesFourOctets(byte tag)
    {
        byte[] value = Dhcpv4OptionCatalog.EncodeServerAddress(
            tag,
            System.Net.IPAddress.Parse("192.0.2.1")
        );

        Assert.Equal(new byte[] { 192, 0, 2, 1 }, value);
    }

    /// <summary>
    ///     Checks that an IPv6 DNS server address occupies one sixteen-byte entry.
    /// </summary>
    [Fact]
    public void Dhcpv6EncodeServerAddress_ForTheDnsOption_GivesSixteenOctets()
    {
        System.Net.IPAddress address = System.Net.IPAddress.Parse("2001:db8::1");

        Assert.Equal(
            address.GetAddressBytes(),
            Dhcpv6OptionCatalog.EncodeServerAddress(23, address)
        );
    }
}
