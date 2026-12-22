using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Dnssec.Tests;

/// <summary>
///     This class tests <see cref="Nsec3Hasher" />: the RFC 5155 §5 salted, iterated hash and the
///     base32hex (RFC 4648 §7) owner name encoding. The tests check determinism and round trips;
///     none compares against a published RFC 5155 test vector.
/// </summary>
public class Nsec3HasherTests
{
    /// <summary>
    ///     Checks that repeating an NSEC3 hash with the same input and parameters yields the same
    ///     bytes.
    /// </summary>
    [Fact]
    public void ComputeHashIsDeterministic()
    {
        DnsName name = DnsName.Parse("www.example.com");
        byte[] salt = [0xAB, 0x12];

        byte[] first = Nsec3Hasher.ComputeHash(1, name, 3, salt);
        byte[] second = Nsec3Hasher.ComputeHash(1, name, 3, salt);

        Assert.Equal(first, second);
    }

    /// <summary>
    ///     Checks that iterations and salt are both reflected in the NSEC3 hash output.
    /// </summary>
    [Fact]
    public void ComputeHashChangesWithIterationsAndSalt()
    {
        DnsName name = DnsName.Parse("www.example.com");

        byte[] noIterations = Nsec3Hasher.ComputeHash(1, name, 0, []);
        byte[] withIterations = Nsec3Hasher.ComputeHash(1, name, 3, []);
        byte[] withSalt = Nsec3Hasher.ComputeHash(1, name, 0, [0xAB]);

        Assert.NotEqual(noIterations, withIterations);
        Assert.NotEqual(noIterations, withSalt);
    }

    /// <summary>
    ///     Checks that an unsupported NSEC3 hash identifier produces an explicit
    ///     unsupported-algorithm error.
    /// </summary>
    [Fact]
    public void UnsupportedHashAlgorithmThrows()
    {
        Assert.Throws<NotSupportedException>(() =>
            Nsec3Hasher.ComputeHash(2, DnsName.Parse("www.example.com"), 0, [])
        );
    }

    /// <summary>
    ///     Checks that serializing and parsing a base32hex label preserves the hash bytes.
    /// </summary>
    [Fact]
    public void Base32HexRoundTrips()
    {
        byte[] hash = Nsec3Hasher.ComputeHash(1, DnsName.Parse("www.example.com"), 3, [0xAB, 0x12]);

        string encoded = Nsec3Hasher.ToBase32Hex(hash);
        byte[] decoded = Nsec3Hasher.FromBase32Hex(encoded);

        Assert.Equal(hash, decoded);
    }

    /// <summary>
    ///     Checks that the hash label retains its zone suffix and can be decoded back to the
    ///     original bytes.
    /// </summary>
    [Fact]
    public void ToOwnerNameAndExtractHashFromOwnerNameRoundTrip()
    {
        DnsName apexName = DnsName.Parse("example.com");
        byte[] hash = Nsec3Hasher.ComputeHash(1, DnsName.Parse("www.example.com"), 3, [0xAB, 0x12]);

        DnsName ownerName = Nsec3Hasher.ToOwnerName(hash, apexName);

        Assert.EndsWith(".example.com.", ownerName.ToString());
        Assert.Equal(hash, Nsec3Hasher.ExtractHashFromOwnerName(ownerName));
    }

    /// <summary>
    ///     Checks that invalid base32hex input returns failure without yielding a partial hash.
    /// </summary>
    [Theory]
    [InlineData("0w")]
    [InlineData("0-")]
    [InlineData("0=")]
    [InlineData("01")]
    [InlineData("0")]
    public void TryFromBase32Hex_InvalidText_ReturnsFalse(string text)
    {
        // "0w", "0-" and "0=" hold characters outside the alphabet; "01" leaves non-zero
        // leftover bits; "0" is a length no whole number of bytes encodes.
        Assert.False(Nsec3Hasher.TryFromBase32Hex(text, out byte[] bytes));
        Assert.Null(bytes);
    }

    /// <summary>
    ///     Checks that differing DNS label case does not alter the bytes returned by the decoder.
    /// </summary>
    [Fact]
    public void TryFromBase32Hex_UpperAndLowerCase_DecodeToTheSameBytes()
    {
        byte[] hash = Nsec3Hasher.ComputeHash(1, DnsName.Parse("www.example.com"), 2, [0x01]);
        string encoded = Nsec3Hasher.ToBase32Hex(hash);

        Assert.True(Nsec3Hasher.TryFromBase32Hex(encoded.ToUpperInvariant(), out byte[] upper));
        Assert.True(Nsec3Hasher.TryFromBase32Hex(encoded.ToLowerInvariant(), out byte[] lower));
        Assert.Equal(hash, upper);
        Assert.Equal(hash, lower);
    }

    /// <summary>
    ///     Checks that the throwing decoder reports a format error for text outside the base32hex
    ///     alphabet.
    /// </summary>
    [Fact]
    public void FromBase32Hex_InvalidText_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => Nsec3Hasher.FromBase32Hex("0w"));
    }

    /// <summary>
    ///     Checks that an invalid owner label is rejected by both the nonthrowing and throwing
    ///     forms of hash extraction.
    /// </summary>
    [Fact]
    public void TryExtractHashFromOwnerName_LabelOutsideTheAlphabet_ReturnsFalse()
    {
        DnsName badName = new([new string('w', 32).Select(c => (byte)c).ToArray(), [1, 2, 3]]);

        Assert.False(Nsec3Hasher.TryExtractHashFromOwnerName(badName, out byte[] hash));
        Assert.Null(hash);
        Assert.Throws<FormatException>(() => Nsec3Hasher.ExtractHashFromOwnerName(badName));
    }
}
