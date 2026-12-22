using System.Security.Cryptography;
using Ninlil.Dns.Server.DnsCrypt;

// Define our namespace.
namespace Ninlil.Dns.Server.DnsCrypt.Tests;

/// <summary>
///     This class tests <see cref="DnsCryptCryptoBox" /> for both ciphers with newly generated
///     keys through libsodium: a round trip recovers the message and a changed ciphertext is
///     rejected.
/// </summary>
public class DnsCryptCryptoBoxTests
{
    private static readonly byte[] Message =
        "the quick brown fox jumps over the lazy dog"u8.ToArray();

    /// <summary>
    ///     Checks that each supported cipher restores the same plaintext through authenticated
    ///     encryption and decryption.
    /// </summary>
    [Theory]
    [InlineData(DnsCryptEsVersion.XSalsa20Poly1305)]
    [InlineData(DnsCryptEsVersion.XChaCha20Poly1305)]
    public void EncryptThenDecrypt_RecoversTheOriginalMessage(DnsCryptEsVersion esVersion)
    {
        (byte[] serverPublicKey, byte[] serverSecretKey) = DnsCryptCryptoBox.GenerateKeyPair(
            esVersion
        );
        (byte[] clientPublicKey, byte[] clientSecretKey) = DnsCryptCryptoBox.GenerateKeyPair(
            esVersion
        );
        byte[] nonce = DnsCryptCryptoBox.GenerateNonce();

        byte[] cipherText = DnsCryptCryptoBox.Encrypt(
            esVersion,
            Message,
            nonce,
            serverPublicKey,
            clientSecretKey
        );
        byte[] plainText = DnsCryptCryptoBox.Decrypt(
            esVersion,
            cipherText,
            nonce,
            clientPublicKey,
            serverSecretKey
        );

        Assert.Equal(Message, plainText);
    }

    /// <summary>
    ///     Checks that changing ciphertext causes authenticated decryption to throw.
    /// </summary>
    [Theory]
    [InlineData(DnsCryptEsVersion.XSalsa20Poly1305)]
    [InlineData(DnsCryptEsVersion.XChaCha20Poly1305)]
    public void Decrypt_RejectsATamperedCipherText(DnsCryptEsVersion esVersion)
    {
        (byte[] serverPublicKey, byte[] serverSecretKey) = DnsCryptCryptoBox.GenerateKeyPair(
            esVersion
        );
        (byte[] clientPublicKey, byte[] clientSecretKey) = DnsCryptCryptoBox.GenerateKeyPair(
            esVersion
        );
        byte[] nonce = DnsCryptCryptoBox.GenerateNonce();

        byte[] cipherText = DnsCryptCryptoBox.Encrypt(
            esVersion,
            Message,
            nonce,
            serverPublicKey,
            clientSecretKey
        );
        byte[] tampered = (byte[])cipherText.Clone();
        tampered[0] ^= 0xFF;

        Assert.Throws<CryptographicException>(() =>
            DnsCryptCryptoBox.Decrypt(esVersion, tampered, nonce, clientPublicKey, serverSecretKey)
        );
    }
}
