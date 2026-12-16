using System.Runtime.InteropServices;
using static Ninlil.Dns.Server.Tsig.Gss.MitGssNative;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     Uses the KDC fixture's ticket cache to initiate a replay-protected exchange. GSS-TSIG
///     requests mutual authentication, replay detection, sequencing and integrity (RFC 3645 §3.1.1).
/// </summary>
internal sealed class MitKerberosInitiator : IDisposable
{
    private readonly byte[] mechanism;
    private nint target;
    private nint context;

    /// <summary>Imports the test realm service name for a direct or negotiated exchange.</summary>
    public MitKerberosInitiator(bool spnego, string service)
    {
        mechanism = spnego ? Spnego : Kerberos;
        using Pinned<byte> type = new(PrincipalName);
        using Pinned<byte> text = new(Utf8.GetBytes(service));
        uint status = ImportName(out uint minor, text.GssBuffer, type.Descriptor, out target);
        RequireSuccess(status, minor, "import test target");
    }

    /// <summary>Whether the initiator has authenticated its acceptor.</summary>
    public bool Complete { get; private set; }

    /// <summary>Consumes the acceptor reply and returns the next token.</summary>
    public byte[] Step(byte[] reply)
    {
        using Pinned<byte> input = new(reply);
        using Pinned<byte> mech = new(mechanism);
        uint status = Init(
            out uint minor,
            0,
            ref context,
            target,
            mech.Descriptor,
            2 | 4 | 8 | 32,
            0,
            0,
            input.GssBuffer,
            0,
            out GssBuffer output,
            0,
            0
        );
        try
        {
            if (status != 1)
                RequireSuccess(status, minor, "initiate test context");
            Complete = status == 0;
            return output.Copy();
        }
        finally
        {
            if (output.Data != 0)
                ReleaseBuffer(out _, ref output);
        }
    }

    /// <summary>Generates the initiator MIC for a DNS message.</summary>
    public byte[] Sign(byte[] message)
    {
        using Pinned<byte> input = new(message);
        uint status = GetMic(out uint minor, context, 0, input.GssBuffer, out GssBuffer mic);
        try
        {
            RequireSuccess(status, minor, "sign test request");
            return mic.Copy();
        }
        finally
        {
            if (mic.Data != 0)
                ReleaseBuffer(out _, ref mic);
        }
    }

    /// <summary>Verifies the acceptor MIC for a DNS message.</summary>
    public bool Verify(byte[] message, byte[] mic)
    {
        using Pinned<byte> input = new(message);
        using Pinned<byte> signature = new(mic);
        return VerifyMic(out _, context, input.GssBuffer, signature.GssBuffer, 0) == 0;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (context != 0)
            DeleteContext(out _, ref context, 0);
        if (target != 0)
            ReleaseName(out _, ref target);
    }

    [DllImport("libgssapi_krb5.so.2", EntryPoint = "gss_init_sec_context")]
    private static extern uint Init(
        out uint minor,
        nint credential,
        ref nint context,
        nint target,
        in Descriptor mechanism,
        uint flags,
        uint lifetime,
        nint bindings,
        in GssBuffer input,
        nint actualMechanism,
        out GssBuffer output,
        nint actualFlags,
        nint actualLifetime
    );
}
