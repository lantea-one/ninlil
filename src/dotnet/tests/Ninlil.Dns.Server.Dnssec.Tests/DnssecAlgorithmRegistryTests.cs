using System.Text;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Dnssec.Algorithms;

// Define our namespace.
namespace Ninlil.Dns.Server.Dnssec.Tests;

/// <summary>
///     This class tests every algorithm <see cref="DnssecAlgorithmRegistry" /> registers: a
///     generate, sign and verify round trip, tamper detection and rejection with another key. It
///     also checks the wire sizes of ECDSA and DSA keys and signatures, that ECC-GOST is
///     absent, and the wording and algorithm names of the signing-refusal sentence.
/// </summary>
public class DnssecAlgorithmRegistryTests
{
    /// <summary>
    ///     Supplies the registered algorithms exercised by the key generation, signature, and
    ///     verification round trips.
    /// </summary>
    public static readonly TheoryData<DnssecAlgorithmEnum> SupportedAlgorithms = new(
        DnssecAlgorithmEnum.RsaMd5,
        DnssecAlgorithmEnum.Dsa,
        DnssecAlgorithmEnum.RsaSha1,
        DnssecAlgorithmEnum.DsaNsec3Sha1,
        DnssecAlgorithmEnum.RsaSha1Nsec3Sha1,
        DnssecAlgorithmEnum.RsaSha256,
        DnssecAlgorithmEnum.RsaSha512,
        DnssecAlgorithmEnum.EcdsaP256Sha256,
        DnssecAlgorithmEnum.EcdsaP384Sha384,
        DnssecAlgorithmEnum.Ed25519,
        DnssecAlgorithmEnum.Ed448
    );

    /// <summary>
    ///     Checks that a new key pair can verify the signature it produces through the registered
    ///     algorithm implementation.
    /// </summary>
    [Theory]
    [MemberData(nameof(SupportedAlgorithms))]
    public void SignThenVerifySucceeds(DnssecAlgorithmEnum algorithmNumber)
    {
        Assert.True(
            DnssecAlgorithmRegistry.TryGetAlgorithm(
                algorithmNumber,
                out IDnssecSigningAlgorithm algorithm
            )
        );

        DnssecKeyPair keyPair = algorithm.GenerateKeyPair();
        byte[] signingInput = Encoding.ASCII.GetBytes($"{algorithmNumber} signing input");
        byte[] signature = algorithm.Sign(signingInput, keyPair.PrivateKeyPkcs8);

        Assert.True(algorithm.Verify(signingInput, signature, keyPair.PublicKeyWireFormat));
    }

    /// <summary>
    ///     Checks that verification depends on the original signing input.
    /// </summary>
    [Theory]
    [MemberData(nameof(SupportedAlgorithms))]
    public void VerifyFailsAgainstATamperedSigningInput(DnssecAlgorithmEnum algorithmNumber)
    {
        DnssecAlgorithmRegistry.TryGetAlgorithm(
            algorithmNumber,
            out IDnssecSigningAlgorithm algorithm
        );
        DnssecKeyPair keyPair = algorithm.GenerateKeyPair();
        byte[] signingInput = Encoding.ASCII.GetBytes($"{algorithmNumber} signing input");
        byte[] signature = algorithm.Sign(signingInput, keyPair.PrivateKeyPkcs8);

        byte[] tamperedInput = Encoding.ASCII.GetBytes($"{algorithmNumber} signing INPUT");

        Assert.False(algorithm.Verify(tamperedInput, signature, keyPair.PublicKeyWireFormat));
    }

    /// <summary>
    ///     Checks that verification rejects a changed signature over the original input.
    /// </summary>
    [Theory]
    [MemberData(nameof(SupportedAlgorithms))]
    public void VerifyFailsAgainstATamperedSignature(DnssecAlgorithmEnum algorithmNumber)
    {
        DnssecAlgorithmRegistry.TryGetAlgorithm(
            algorithmNumber,
            out IDnssecSigningAlgorithm algorithm
        );
        DnssecKeyPair keyPair = algorithm.GenerateKeyPair();
        byte[] signingInput = Encoding.ASCII.GetBytes($"{algorithmNumber} signing input");
        byte[] signature = algorithm.Sign(signingInput, keyPair.PrivateKeyPkcs8);

        byte[] tamperedSignature = [.. signature];
        tamperedSignature[^1] ^= 0xFF;

        Assert.False(
            algorithm.Verify(signingInput, tamperedSignature, keyPair.PublicKeyWireFormat)
        );
    }

    /// <summary>
    ///     Checks that verification rejects a valid signature presented with an unrelated public
    ///     key.
    /// </summary>
    [Theory]
    [MemberData(nameof(SupportedAlgorithms))]
    public void VerifyFailsAgainstADifferentKeyPairsPublicKey(DnssecAlgorithmEnum algorithmNumber)
    {
        DnssecAlgorithmRegistry.TryGetAlgorithm(
            algorithmNumber,
            out IDnssecSigningAlgorithm algorithm
        );
        DnssecKeyPair keyPair = algorithm.GenerateKeyPair();
        DnssecKeyPair otherKeyPair = algorithm.GenerateKeyPair();
        byte[] signingInput = Encoding.ASCII.GetBytes($"{algorithmNumber} signing input");
        byte[] signature = algorithm.Sign(signingInput, keyPair.PrivateKeyPkcs8);

        Assert.False(algorithm.Verify(signingInput, signature, otherKeyPair.PublicKeyWireFormat));
    }

    /// <summary>
    ///     Keeps the unsupported ECC-GOST algorithm out of the available implementation registry.
    /// </summary>
    [Fact]
    public void EccGostIsNotRegistered()
    {
        // No well-maintained, audited .NET implementation exists for the GOST curves.
        Assert.False(DnssecAlgorithmRegistry.TryGetAlgorithm(DnssecAlgorithmEnum.EccGost, out _));
    }

    /// <summary>
    ///     Checks the public key width required for DNSKEY output with P-256.
    /// </summary>
    [Fact]
    public void EcdsaP256PublicKeyIsExactly64Bytes()
    {
        DnssecAlgorithmRegistry.TryGetAlgorithm(
            DnssecAlgorithmEnum.EcdsaP256Sha256,
            out IDnssecSigningAlgorithm algorithm
        );

        Assert.Equal(64, algorithm.GenerateKeyPair().PublicKeyWireFormat.Length);
    }

    /// <summary>
    ///     Checks the public key width required for DNSKEY output with P-384.
    /// </summary>
    [Fact]
    public void EcdsaP384PublicKeyIsExactly96Bytes()
    {
        DnssecAlgorithmRegistry.TryGetAlgorithm(
            DnssecAlgorithmEnum.EcdsaP384Sha384,
            out IDnssecSigningAlgorithm algorithm
        );

        Assert.Equal(96, algorithm.GenerateKeyPair().PublicKeyWireFormat.Length);
    }

    /// <summary>
    ///     Checks that DNSKEY output for Ed25519 contains one 32-byte public key.
    /// </summary>
    [Fact]
    public void Ed25519PublicKeyIsExactly32Bytes()
    {
        DnssecAlgorithmRegistry.TryGetAlgorithm(
            DnssecAlgorithmEnum.Ed25519,
            out IDnssecSigningAlgorithm algorithm
        );

        Assert.Equal(32, algorithm.GenerateKeyPair().PublicKeyWireFormat.Length);
    }

    /// <summary>
    ///     Checks that DNSKEY output for Ed448 contains one 57-byte public key.
    /// </summary>
    [Fact]
    public void Ed448PublicKeyIsExactly57Bytes()
    {
        DnssecAlgorithmRegistry.TryGetAlgorithm(
            DnssecAlgorithmEnum.Ed448,
            out IDnssecSigningAlgorithm algorithm
        );

        Assert.Equal(57, algorithm.GenerateKeyPair().PublicKeyWireFormat.Length);
    }

    /// <summary>
    ///     Checks that a 1024-bit DSA DNSKEY carries the RFC 2536 T value and all fixed-width
    ///     components.
    /// </summary>
    [Fact]
    public void DsaPublicKeyMatchesRfc2536T8ShapeFor1024BitKey()
    {
        DnssecAlgorithmRegistry.TryGetAlgorithm(
            DnssecAlgorithmEnum.Dsa,
            out IDnssecSigningAlgorithm algorithm
        );

        DnssecKeyPair keyPair = algorithm.GenerateKeyPair();

        // T=8 -> 1 (T byte) + 20 (Q) + 3 * 128 (P, G, Y, each 64+8*8=128 bytes) = 405 bytes.
        Assert.Equal(1 + 20 + 3 * 128, keyPair.PublicKeyWireFormat.Length);
        Assert.Equal(8, keyPair.PublicKeyWireFormat[0]);
    }

    /// <summary>
    ///     Checks the DSA signature width and its use of the same T value as the DNSKEY.
    /// </summary>
    [Fact]
    public void DsaSignatureMatchesRfc2536ShapeAndSharesThePublicKeysTByte()
    {
        DnssecAlgorithmRegistry.TryGetAlgorithm(
            DnssecAlgorithmEnum.Dsa,
            out IDnssecSigningAlgorithm algorithm
        );
        DnssecKeyPair keyPair = algorithm.GenerateKeyPair();

        byte[] signature = algorithm.Sign(Encoding.ASCII.GetBytes("dsa"), keyPair.PrivateKeyPkcs8);

        // T=1 + R=20 + S=20 = 41 bytes.
        Assert.Equal(41, signature.Length);
        Assert.Equal(keyPair.PublicKeyWireFormat[0], signature[0]);
    }

    /// <summary>
    ///     Checks that signing refusals use the registry mnemonic so an operator can identify the
    ///     algorithm.
    /// </summary>
    [Theory]
    [InlineData(
        DnssecAlgorithmEnum.RsaMd5,
        "DNSSEC algorithm 'RSAMD5' is prohibited for signing (RFC 9904 §3)."
    )]
    [InlineData(
        DnssecAlgorithmEnum.Dsa,
        "DNSSEC algorithm 'DSA' is prohibited for signing (RFC 9904 §3)."
    )]
    [InlineData(
        DnssecAlgorithmEnum.DsaNsec3Sha1,
        "DNSSEC algorithm 'DSA-NSEC3-SHA1' is prohibited for signing (RFC 9904 §3)."
    )]
    [InlineData(
        DnssecAlgorithmEnum.EccGost,
        "DNSSEC algorithm 'ECC-GOST' is prohibited for signing (RFC 9904 §3)."
    )]
    [InlineData(
        DnssecAlgorithmEnum.RsaSha1,
        "Ninlil does not sign with 'RSASHA1' (RFC 9904 §3 marks it NOT RECOMMENDED for signing)."
    )]
    [InlineData(
        DnssecAlgorithmEnum.RsaSha1Nsec3Sha1,
        "Ninlil does not sign with 'RSASHA1-NSEC3-SHA1' (RFC 9904 §3 marks it NOT RECOMMENDED for signing)."
    )]
    public void DescribeSigningRefusal_ForARefusedAlgorithm_NamesItByItsIanaMnemonic(
        DnssecAlgorithmEnum algorithm,
        string expected
    ) => Assert.Equal(expected, DnssecAlgorithmRegistry.DescribeSigningRefusal(algorithm));

    /// <summary>
    ///     Checks that an algorithm permitted for signing has no refusal explanation.
    /// </summary>
    [Fact]
    public void DescribeSigningRefusal_ForAPermittedAlgorithm_ReturnsNull() =>
        Assert.Null(
            DnssecAlgorithmRegistry.DescribeSigningRefusal(DnssecAlgorithmEnum.EcdsaP256Sha256)
        );
}
