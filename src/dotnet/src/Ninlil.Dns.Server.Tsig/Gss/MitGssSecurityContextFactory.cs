using System.Security.Authentication;
using static Ninlil.Dns.Server.Tsig.Gss.MitGssNative;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Gss;

/// <summary>
///     Creates MIT Kerberos acceptors bound to the configured service principal and keytab.
///     Each negotiation acquires credentials from that file, allowing a replaced keytab to
///     take effect for future connections without changing the process environment.
/// </summary>
internal sealed class MitGssSecurityContextFactory : IGssSecurityContextFactory
{
    private readonly string keytabPath;
    private readonly string servicePrincipalName;

    /// <summary>Configures the keytab's absolute path and the full service/host@REALM principal.</summary>
    public MitGssSecurityContextFactory(string keytabPath, string servicePrincipalName)
    {
        if (
            string.IsNullOrWhiteSpace(keytabPath)
            || keytabPath.Contains('\0')
            || !Path.IsPathFullyQualified(keytabPath)
        )
            throw new ArgumentException(
                "The Kerberos keytab path must be absolute.",
                nameof(keytabPath)
            );

        ArgumentException.ThrowIfNullOrWhiteSpace(servicePrincipalName);
        int slash = servicePrincipalName.IndexOf('/');
        int realm = servicePrincipalName.LastIndexOf('@');
        if (
            slash <= 0
            || realm <= slash + 1
            || realm == servicePrincipalName.Length - 1
            || servicePrincipalName.Any(char.IsControl)
        )
            throw new ArgumentException(
                "Use a full service/host@REALM Kerberos principal.",
                nameof(servicePrincipalName)
            );

        this.keytabPath = keytabPath;
        this.servicePrincipalName = servicePrincipalName;
    }

    /// <inheritdoc />
    public IGssSecurityContext Create() => new MitGssSecurityContext(this);

    /// <summary>
    ///     Acquires both the direct Kerberos credential and the SPNEGO credential, restricting
    ///     the latter to Kerberos (RFC 3645 §9). Both handles belong to the caller on success.
    /// </summary>
    internal (nint Name, nint Credential) Acquire()
    {
        using Pinned<byte> principal = new(Utf8.GetBytes(servicePrincipalName));
        using Pinned<byte> nameType = new(PrincipalName);
        using Pinned<byte> krb5 = new(Kerberos);
        using Pinned<byte> spnego = new(Spnego);
        using Pinned<Descriptor> mechanisms = new([krb5.Descriptor, spnego.Descriptor]);
        using Pinned<Descriptor> krb5Only = new([krb5.Descriptor]);
        using Pinned<byte> key = new("keytab\0"u8.ToArray());
        using Pinned<byte> file = new(Utf8.GetBytes("FILE:" + keytabPath + "\0"));
        using Pinned<nint> pair = new([key.Pointer, file.Pointer]);
        Descriptor store = new(1, pair.Pointer);
        nint name = 0;
        nint credential = 0;
        nint actual = 0;
        try
        {
            uint status = ImportName(
                out uint minor,
                principal.GssBuffer,
                nameType.Descriptor,
                out name
            );
            RequireSuccess(status, minor, "import service principal");
            status = AcquireCredential(
                out minor,
                name,
                0,
                mechanisms.GssBuffer,
                2,
                store,
                out credential,
                out actual,
                0
            );
            RequireSuccess(status, minor, "acquire keytab credential");

            // GSS can return success when it acquired only a subset of the mechanisms requested.
            foreach (Descriptor mechanism in new[] { krb5.Descriptor, spnego.Descriptor })
            {
                status = TestMembership(out minor, mechanism, actual, out int present);
                RequireSuccess(status, minor, "inspect credential mechanisms");
                if (present == 0)
                    throw new AuthenticationException(
                        "MIT GSS could not acquire both Kerberos and SPNEGO credentials."
                    );
            }

            status = SetNegotiationMechanisms(out minor, credential, krb5Only.GssBuffer);
            RequireSuccess(status, minor, "restrict SPNEGO to Kerberos");
            return (name, credential);
        }
        catch
        {
            if (credential != 0)
                ReleaseCredential(out _, ref credential);
            if (name != 0)
                ReleaseName(out _, ref name);
            throw;
        }
        finally
        {
            if (actual != 0)
                ReleaseOidSet(out _, ref actual);
        }
    }
}
