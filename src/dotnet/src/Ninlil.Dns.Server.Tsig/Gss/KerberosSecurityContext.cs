using System.Buffers;
using System.ComponentModel;
using System.Net.Security;
using System.Security.Authentication;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Gss;

/// <summary>
///     Adapts a server Kerberos exchange and its native MIC operations to the security context
///     created by <see cref="KerberosSecurityContextFactory" />.
/// </summary>
internal sealed class KerberosSecurityContext : IGssSecurityContext
{
    private const string KerberosPackage = "Kerberos";
    private NegotiateAuthentication authentication;
    private bool failed;
    private bool disposed;

    /// <inheritdoc />
    public bool IsComplete => RemotePrincipal is not null;

    /// <inheritdoc />
    public string RemotePrincipal { get; private set; }

    /// <inheritdoc />
    public bool Step(byte[] token, out byte[] outToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (IsComplete || failed)
            throw new InvalidOperationException("The Kerberos exchange has already ended.");

        ArgumentNullException.ThrowIfNull(token);
        outToken = [];

        try
        {
            // Acquire credentials only once the acceptor receives a token to process.
            authentication ??= new NegotiateAuthentication(
                new NegotiateAuthenticationServerOptions
                {
                    // RFC 3645 §9 requires SPNEGO. Only a Kerberos result can authorize the peer.
                    Package = "Negotiate",
                    RequiredProtectionLevel = ProtectionLevel.Sign,
                }
            );

            byte[] response = authentication.GetOutgoingBlob(
                token,
                out NegotiateAuthenticationStatusCode status
            );
            if (status == NegotiateAuthenticationStatusCode.ContinueNeeded)
            {
                outToken = response ?? [];
                return false;
            }

            // Some providers mark their exchange finished even on failure. Only Completed can
            // authorize MIC operations, and RFC 3645 §5 requires integrity protection.
            if (status != NegotiateAuthenticationStatusCode.Completed)
                throw new AuthenticationException($"Kerberos authentication failed ({status}).");

            if (
                !authentication.IsAuthenticated
                || !authentication.IsMutuallyAuthenticated
                || !authentication.IsSigned
                || !string.Equals(authentication.Package, KerberosPackage, StringComparison.Ordinal)
            )
                throw new AuthenticationException(
                    "The provider did not establish a mutually authenticated, signed Kerberos context."
                );

            string principal = authentication.RemoteIdentity.Name;
            if (string.IsNullOrEmpty(principal))
                throw new AuthenticationException(
                    "The Kerberos context has no authenticated peer name."
                );

            RemotePrincipal = principal;
            outToken = response ?? [];
            return true;
        }
        catch (Exception exception)
        {
            // An unrecoverable exchange cannot resume, even if the provider exposes a context.
            failed = true;
            authentication?.Dispose();
            authentication = null;
            if (exception is Win32Exception)
                throw new AuthenticationException(
                    "The Kerberos provider could not complete authentication.",
                    exception
                );

            throw;
        }
    }

    /// <inheritdoc />
    public byte[] GetMic(ReadOnlySpan<byte> message)
    {
        RequireComplete();
        ArrayBufferWriter<byte> mic = new();
        authentication.ComputeIntegrityCheck(message, mic);
        return mic.WrittenSpan.ToArray();
    }

    /// <inheritdoc />
    public bool VerifyMic(ReadOnlySpan<byte> message, ReadOnlySpan<byte> mic)
    {
        RequireComplete();
        if (mic.IsEmpty)
            return false;

        try
        {
            return authentication.VerifyIntegrityCheck(message, mic);
        }
        catch (Win32Exception)
        {
            // The Windows SSPI provider reports rejected signatures through native status exceptions.
            return false;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        disposed = true;
        RemotePrincipal = null;
        authentication?.Dispose();
        authentication = null;
    }

    private void RequireComplete()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!IsComplete)
            throw new InvalidOperationException(
                "The Kerberos exchange has not completed successfully."
            );
    }
}
