using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Text;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Gss;

/// <summary>
///     MIT GSS-API C bindings used by the Linux acceptor. OID lengths and credential-store
///     counts are 32-bit, while buffer lengths and OID-set counts have native pointer width.
/// </summary>
internal static class MitGssNative
{
    private const string Library = "libgssapi_krb5.so.2";
    internal static readonly byte[] Kerberos =
    [
        0x2a,
        0x86,
        0x48,
        0x86,
        0xf7,
        0x12,
        0x01,
        0x02,
        0x02,
    ];
    internal static readonly byte[] Spnego = [0x2b, 0x06, 0x01, 0x05, 0x05, 0x02];
    internal static readonly byte[] PrincipalName = [.. Kerberos, 0x01];
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>Represents gss_buffer_desc and gss_OID_set_desc, which have the same C layout.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct GssBuffer(nuint length, nint data)
    {
        internal readonly nuint Length = length;
        internal readonly nint Data = data;

        internal byte[] Copy()
        {
            if (Length > ushort.MaxValue || (Length != 0 && Data == 0))
                throw new AuthenticationException(
                    "The GSS provider returned an invalid DNS token or name."
                );
            if (Length == 0)
                return [];
            byte[] result = new byte[(int)Length];
            Marshal.Copy(Data, result, 0, result.Length);
            return result;
        }
    }

    /// <summary>Represents an OID or a credential-store descriptor, both a uint32 followed by a pointer.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct Descriptor(uint count, nint data)
    {
        internal readonly uint Count = count;
        internal readonly nint Data = data;
    }

    /// <summary>Keeps a blittable array and its pointer valid for the duration of a GSS call.</summary>
    internal sealed class Pinned<T>(T[] items) : IDisposable
        where T : unmanaged
    {
        private GCHandle handle = GCHandle.Alloc(items, GCHandleType.Pinned);
        internal nint Pointer => handle.AddrOfPinnedObject();
        internal GssBuffer GssBuffer => new((nuint)items.Length, Pointer);
        internal Descriptor Descriptor => new((uint)items.Length, Pointer);

        /// <inheritdoc />
        public void Dispose()
        {
            if (handle.IsAllocated)
                handle.Free();
        }
    }

    internal static bool IsKerberos(nint mechanism)
    {
        if (mechanism == 0)
            return false;
        Descriptor oid = Marshal.PtrToStructure<Descriptor>(mechanism);
        if (oid.Count != Kerberos.Length || oid.Data == 0)
            return false;
        for (int i = 0; i < Kerberos.Length; i++)
            if (Marshal.ReadByte(oid.Data, i) != Kerberos[i])
                return false;
        return true;
    }

    internal static void RequireSuccess(uint status, uint minor, string operation)
    {
        if (status != 0)
            throw new AuthenticationException(
                $"MIT GSS {operation} failed (major 0x{status:x8}, minor 0x{minor:x8})."
            );
    }

    [DllImport(Library, EntryPoint = "gss_import_name")]
    internal static extern uint ImportName(
        out uint minor,
        in GssBuffer text,
        in Descriptor type,
        out nint name
    );

    [DllImport(Library, EntryPoint = "gss_acquire_cred_from")]
    internal static extern uint AcquireCredential(
        out uint minor,
        nint name,
        uint time,
        in GssBuffer mechanisms,
        int usage,
        in Descriptor store,
        out nint credential,
        out nint actualMechanisms,
        nint lifetime
    );

    [DllImport(Library, EntryPoint = "gss_test_oid_set_member")]
    internal static extern uint TestMembership(
        out uint minor,
        in Descriptor mechanism,
        nint actual,
        out int present
    );

    [DllImport(Library, EntryPoint = "gss_set_neg_mechs")]
    internal static extern uint SetNegotiationMechanisms(
        out uint minor,
        nint credential,
        in GssBuffer mechanisms
    );

    [DllImport(Library, EntryPoint = "gss_accept_sec_context")]
    internal static extern uint Accept(
        out uint minor,
        ref nint context,
        nint credential,
        in GssBuffer input,
        nint channelBindings,
        nint source,
        nint mechanism,
        out GssBuffer output,
        nint flags,
        nint lifetime,
        nint delegatedCredential
    );

    [DllImport(Library, EntryPoint = "gss_inquire_context")]
    internal static extern uint Inquire(
        out uint minor,
        nint context,
        out nint source,
        out nint target,
        out uint lifetime,
        out nint mechanism,
        out uint flags,
        out int localInitiator,
        out int open
    );

    // The acceptor's reported lifetime includes MIT's configured clock-skew allowance.
    // Read the same library profile so a signing context never outlives the service ticket.
    internal static int ClockSkewSeconds()
    {
        RequireSuccess(
            (uint)InitializeKerberos(out nint kerberos),
            0,
            "initialize Kerberos profile"
        );
        try
        {
            RequireSuccess(
                (uint)GetProfile(kerberos, out nint profile),
                0,
                "open Kerberos profile"
            );
            try
            {
                if (
                    GetInteger(profile, "libdefaults", "clockskew", 0, 300, out int seconds) != 0
                    || seconds < 0
                )
                    throw new AuthenticationException(
                        "The Kerberos clock-skew allowance is invalid."
                    );
                return seconds;
            }
            finally
            {
                ReleaseProfile(profile);
            }
        }
        finally
        {
            FreeKerberos(kerberos);
        }
    }

    [DllImport("libkrb5.so.3", EntryPoint = "krb5_init_context")]
    private static extern int InitializeKerberos(out nint kerberos);

    [DllImport("libkrb5.so.3", EntryPoint = "krb5_free_context")]
    private static extern void FreeKerberos(nint kerberos);

    [DllImport("libkrb5.so.3", EntryPoint = "krb5_get_profile")]
    private static extern int GetProfile(nint kerberos, out nint profile);

    [DllImport("libkrb5.so.3", EntryPoint = "profile_get_integer", CharSet = CharSet.Ansi)]
    private static extern nint GetInteger(
        nint profile,
        string section,
        string variable,
        nint subkey,
        int defaultValue,
        out int value
    );

    [DllImport("libkrb5.so.3", EntryPoint = "profile_release")]
    private static extern void ReleaseProfile(nint profile);

    [DllImport(Library, EntryPoint = "gss_compare_name")]
    internal static extern uint CompareName(out uint minor, nint left, nint right, out int equal);

    [DllImport(Library, EntryPoint = "gss_display_name")]
    internal static extern uint DisplayName(
        out uint minor,
        nint name,
        out GssBuffer text,
        nint type
    );

    [DllImport(Library, EntryPoint = "gss_get_mic")]
    internal static extern uint GetMic(
        out uint minor,
        nint context,
        uint qop,
        in GssBuffer message,
        out GssBuffer mic
    );

    [DllImport(Library, EntryPoint = "gss_verify_mic")]
    internal static extern uint VerifyMic(
        out uint minor,
        nint context,
        in GssBuffer message,
        in GssBuffer mic,
        nint qop
    );

    [DllImport(Library, EntryPoint = "gss_release_buffer")]
    internal static extern uint ReleaseBuffer(out uint minor, ref GssBuffer buffer);

    [DllImport(Library, EntryPoint = "gss_release_oid_set")]
    internal static extern uint ReleaseOidSet(out uint minor, ref nint set);

    [DllImport(Library, EntryPoint = "gss_release_name")]
    internal static extern uint ReleaseName(out uint minor, ref nint name);

    [DllImport(Library, EntryPoint = "gss_release_cred")]
    internal static extern uint ReleaseCredential(out uint minor, ref nint credential);

    [DllImport(Library, EntryPoint = "gss_delete_sec_context")]
    internal static extern uint DeleteContext(out uint minor, ref nint context, nint output);
}
