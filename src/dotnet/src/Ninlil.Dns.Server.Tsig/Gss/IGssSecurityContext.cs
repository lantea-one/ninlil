using System.Security.Authentication;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Gss;

/// <summary>
///     Accepts security tokens from one peer and provides the message integrity operations for
///     GSS-TSIG (RFC 3645). The caller owns the context and serializes its operations.
/// </summary>
public interface IGssSecurityContext : IDisposable
{
    /// <summary>
    ///     Gets whether negotiation is complete and the context is available for signing.
    /// </summary>
    bool IsComplete { get; }

    /// <summary>
    ///     Gets the authenticated peer name in the provider's format, or <see langword="null" />
    ///     when the context is unavailable for signing.
    /// </summary>
    string RemotePrincipal { get; }

    /// <summary>
    ///     Gets the established context's expiration from the security provider. A provider
    ///     without lifetime information cannot supply a context for the server's key store.
    /// </summary>
    DateTimeOffset? ExpiresAtUtc => null;

    /// <summary>
    ///     Processes one incoming token. Any output token accompanies the result of the step,
    ///     including the final step.
    /// </summary>
    /// <param name="token">The incoming token from the peer.</param>
    /// <param name="outToken">The token to send to the peer, or an empty array if none is due.</param>
    /// <returns>Whether negotiation is complete. A false result means another step is needed.</returns>
    /// <exception cref="AuthenticationException">
    ///     The provider rejects the exchange. The caller must start a new context to retry.
    /// </exception>
    /// <exception cref="InvalidOperationException">The exchange has already completed or failed.</exception>
    /// <exception cref="ObjectDisposedException">The context is disposed.</exception>
    bool Step(byte[] token, out byte[] outToken);

    /// <summary>
    ///     Gets the message integrity code (MIC) over the supplied bytes.
    /// </summary>
    /// <exception cref="InvalidOperationException">Negotiation has not completed successfully.</exception>
    /// <exception cref="ObjectDisposedException">The context is disposed.</exception>
    byte[] GetMic(ReadOnlySpan<byte> message);

    /// <summary>
    ///     Verifies the peer's MIC over the supplied bytes.
    /// </summary>
    /// <returns>Whether the context verifies the MIC.</returns>
    /// <exception cref="InvalidOperationException">Negotiation has not completed successfully.</exception>
    /// <exception cref="ObjectDisposedException">The context is disposed.</exception>
    bool VerifyMic(ReadOnlySpan<byte> message, ReadOnlySpan<byte> mic);
}
