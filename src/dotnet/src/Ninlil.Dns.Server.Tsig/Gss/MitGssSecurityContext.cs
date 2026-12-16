using System.Security.Authentication;
using static Ninlil.Dns.Server.Tsig.Gss.MitGssNative;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Gss;

/// <summary>
///     Owns the native names, credential and context for one client's GSS-TSIG negotiation.
///     The store serializes operations on each instance, including disposal.
/// </summary>
internal sealed class MitGssSecurityContext(MitGssSecurityContextFactory factory)
    : IGssSecurityContext
{
    private nint service;
    private nint credential;
    private nint context;
    private int clockSkew;
    private bool failed;
    private bool disposed;

    /// <inheritdoc />
    public bool IsComplete => RemotePrincipal is not null;

    /// <inheritdoc />
    public string RemotePrincipal { get; private set; }

    /// <inheritdoc />
    public DateTimeOffset? ExpiresAtUtc { get; private set; }

    /// <inheritdoc />
    public bool Step(byte[] token, out byte[] outToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (IsComplete || failed)
            throw new InvalidOperationException("The Kerberos exchange has already ended.");
        ArgumentNullException.ThrowIfNull(token);
        outToken = [];
        GssBuffer output = default;
        try
        {
            if (credential == 0)
            {
                clockSkew = ClockSkewSeconds();
                (service, credential) = factory.Acquire();
            }

            using Pinned<byte> input = new(token);
            uint status = Accept(
                out uint minor,
                ref context,
                credential,
                input.GssBuffer,
                0,
                0,
                0,
                out output,
                0,
                0,
                0
            );
            if (status == 1) // GSS_S_CONTINUE_NEEDED
            {
                outToken = output.Copy();
                return false;
            }
            RequireSuccess(status, minor, "accept context");
            Establish();
            outToken = output.Copy();
            return true;
        }
        catch (Exception exception)
        {
            failed = true;
            Release();
            if (exception is DllNotFoundException or EntryPointNotFoundException)
                throw new AuthenticationException(
                    "The MIT Kerberos GSS provider is unavailable.",
                    exception
                );
            if (exception is System.Text.DecoderFallbackException)
                throw new AuthenticationException(
                    "The peer principal is not valid UTF-8.",
                    exception
                );
            throw;
        }
        finally
        {
            if (output.Data != 0)
                ReleaseBuffer(out _, ref output);
        }
    }

    private void Establish()
    {
        // RFC 3645 §4.1.2 obtains the authenticated principal, flags and finite lifetime
        // from the acceptor. The mechanism returned for a completed context must be Kerberos.
        DateTimeOffset beforeInquiry = DateTimeOffset.UtcNow;
        uint status = Inquire(
            out uint minor,
            context,
            out nint source,
            out nint target,
            out uint lifetime,
            out nint mechanism,
            out uint flags,
            out int initiator,
            out int open
        );
        GssBuffer display = default;
        try
        {
            RequireSuccess(status, minor, "inspect established context");

            const uint required = 2 | 4 | 32; // GSS_C_MUTUAL_FLAG, GSS_C_REPLAY_FLAG, GSS_C_INTEG_FLAG
            if (
                open == 0
                || initiator != 0
                || !IsKerberos(mechanism)
                || (flags & required) != required
                || (flags & 64) != 0
                || lifetime == uint.MaxValue
                || lifetime <= clockSkew
                || clockSkew != ClockSkewSeconds()
            )
                throw new AuthenticationException(
                    $"MIT GSS context properties did not meet requirements (flags {flags:x}, open {open}, initiator {initiator}, Kerberos {IsKerberos(mechanism)}, lifetime {lifetime})."
                );

            status = CompareName(out minor, service, target, out int equal);
            RequireSuccess(status, minor, "check service principal");
            if (equal == 0)
                throw new AuthenticationException(
                    "The negotiated service principal differs from the configured principal."
                );
            status = DisplayName(out minor, source, out display, 0);
            RequireSuccess(status, minor, "read peer principal");
            string principal = Utf8.GetString(display.Copy());
            if (string.IsNullOrWhiteSpace(principal) || principal.Any(char.IsControl))
                throw new AuthenticationException(
                    "The Kerberos context has an invalid peer principal."
                );
            ExpiresAtUtc = DateTimeOffset.FromUnixTimeSeconds(
                beforeInquiry.ToUnixTimeSeconds() + lifetime - clockSkew
            );
            RemotePrincipal = principal;
        }
        finally
        {
            if (display.Data != 0)
                ReleaseBuffer(out _, ref display);
            if (source != 0)
                ReleaseName(out _, ref source);
            if (target != 0)
                ReleaseName(out _, ref target);
        }
    }

    /// <inheritdoc />
    public byte[] GetMic(ReadOnlySpan<byte> message)
    {
        RequireActive();
        using Pinned<byte> input = new(message.ToArray());
        uint status = MitGssNative.GetMic(
            out uint minor,
            context,
            0,
            input.GssBuffer,
            out GssBuffer output
        );
        try
        {
            RequireSuccess(status, minor, "sign message");
            return output.Copy();
        }
        finally
        {
            if (output.Data != 0)
                ReleaseBuffer(out _, ref output);
        }
    }

    /// <inheritdoc />
    public bool VerifyMic(ReadOnlySpan<byte> message, ReadOnlySpan<byte> mic)
    {
        RequireActive();
        if (mic.IsEmpty)
            return false;
        using Pinned<byte> input = new(message.ToArray());
        using Pinned<byte> checksum = new(mic.ToArray());
        // RFC 3645 §5.2 rejects supplementary replay and sequencing statuses as well as errors.
        return MitGssNative.VerifyMic(out _, context, input.GssBuffer, checksum.GssBuffer, 0) == 0;
    }

    private void RequireActive()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!IsComplete)
            throw new InvalidOperationException(
                "The Kerberos exchange has not completed successfully."
            );
        if (ExpiresAtUtc <= DateTimeOffset.UtcNow)
            throw new AuthenticationException("The Kerberos context has expired.");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        disposed = true;
        Release();
    }

    private void Release()
    {
        RemotePrincipal = null;
        ExpiresAtUtc = null;
        if (context != 0)
            DeleteContext(out _, ref context, 0);
        if (credential != 0)
            ReleaseCredential(out _, ref credential);
        if (service != 0)
            ReleaseName(out _, ref service);
    }
}
