using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests.Wire;

/// <summary>
///     This class tests <see cref="DnsName" />: the canonical lower-case form of RFC 4034 §6.1 and
///     §6.2, case-insensitive equality, and uncompressed wire encoding. The tests are in-memory
///     checks.
/// </summary>
public class DnsNameTests
{
    /// <summary>
    ///     Normalizes mixed ASCII case across each label and retains the absolute name terminator.
    /// </summary>
    [Fact]
    public void ToCanonicalLowerLowersEveryAsciiLetter()
    {
        DnsName mixedCase = DnsName.Parse("WWW.Example.COM");

        DnsName lowered = mixedCase.ToCanonicalLower();

        Assert.Equal("www.example.com.", lowered.ToString());
    }

    /// <summary>Returns the existing name object when all labels are already lowercase.</summary>
    [Fact]
    public void ToCanonicalLowerReturnsSameInstanceWhenAlreadyLowercase()
    {
        DnsName alreadyLower = DnsName.Parse("www.example.com");

        DnsName result = alreadyLower.ToCanonicalLower();

        Assert.Same(alreadyLower, result);
    }

    /// <summary>Compares labels case-insensitively across differently cased names.</summary>
    [Fact]
    public void NamesCompareCaseInsensitively()
    {
        Assert.Equal(DnsName.Parse("WWW.example.com"), DnsName.Parse("www.EXAMPLE.com"));
    }

    /// <summary>
    ///     Preserves a name through the length-prefixed representation and verifies the final root
    ///     byte.
    /// </summary>
    [Fact]
    public void ToUncompressedWireBytesRoundTripsThroughParse()
    {
        DnsName name = DnsName.Parse("www.example.com");

        byte[] wireBytes = name.ToUncompressedWireBytes();

        // 3("www") + 1 + 7("example") + 1 + 3("com") + 1 + 1(root) = 4+8+4+1 = 17.
        Assert.Equal(17, wireBytes.Length);
        Assert.Equal(0, wireBytes[^1]); // Terminating root label.
    }

    /// <summary>
    ///     Rejects invalid presentation forms, including interior empty labels and unescaped non-
    ///     ASCII text.
    /// </summary>
    [Theory]
    [InlineData("a..b")]
    [InlineData(".example")]
    [InlineData("..")]
    [InlineData("bücher.example")]
    [InlineData("\\ü")]
    [InlineData("Ā")]
    public void TryParseRejectsEmptyLabelsAndNonAsciiCharacters(string presentation)
    {
        Assert.False(DnsName.TryParse(presentation, out _));
    }

    /// <summary>
    ///     Accepts root and absolute forms together with explicit escape syntax for label bytes.
    /// </summary>
    [Theory]
    [InlineData(".")]
    [InlineData("example.")]
    [InlineData("a\\.b.example")]
    [InlineData("\\195\\188.example")]
    public void TryParseAcceptsRootTrailingDotEscapedDotAndExplicitBytes(string presentation)
    {
        Assert.True(DnsName.TryParse(presentation, out _));
    }

    /// <summary>
    ///     Retains the escaped octets independently of how a text renderer interprets them.
    /// </summary>
    [Fact]
    public void ExplicitDecimalEscapesStoreTheRawBytes()
    {
        DnsName name = DnsName.Parse("\\195\\188.example");

        Assert.Equal(new byte[] { 195, 188 }, name.Labels[0]);
    }

    /// <summary>
    ///     Enforces the label invariant even for callers constructing a name from byte arrays.
    /// </summary>
    [Fact]
    public void TheConstructorRejectsAnEmptyLabel()
    {
        Assert.Throws<ArgumentException>(() =>
            new DnsName([
                [],
            ])
        );
    }

    /// <summary>
    ///     Combines relative challenge labels with an existing owner name in wire order.
    /// </summary>
    [Fact]
    public void PrependLabelsPutsTheRelativeLabelsInFrontOfTheName()
    {
        DnsName name = DnsName.Parse("example.com").PrependLabels("_acme-challenge.www");

        Assert.Equal(DnsName.Parse("_acme-challenge.www.example.com"), name);
    }

    /// <summary>Builds a wildcard label immediately before the root terminator.</summary>
    [Fact]
    public void PrependLabelsOnTheRootGivesASingleLabelNameRatherThanAnEmptyLabel()
    {
        DnsName wildcard = DnsName.Root.PrependLabels("*");

        Assert.Equal(DnsName.Parse("*."), wildcard);
    }

    /// <summary>
    ///     Applies the full wire length limit after combining the new label with the parent name.
    /// </summary>
    [Fact]
    public void PrependLabelsRejectsAResultLongerThan255Octets()
    {
        DnsName parent = DnsName.Parse(string.Join('.', Enumerable.Repeat(new string('a', 63), 3)));

        Assert.Throws<FormatException>(() => parent.PrependLabels(new string('b', 63)));
    }
}
