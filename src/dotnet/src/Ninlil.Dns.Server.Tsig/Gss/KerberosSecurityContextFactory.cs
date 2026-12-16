// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Gss;

/// <summary>
///     Creates GSS-TSIG acceptors that use the operating system's Kerberos provider and the
///     default service credentials of the Ninlil process.
/// </summary>
public sealed class KerberosSecurityContextFactory : IGssSecurityContextFactory
{
    /// <inheritdoc />
    public IGssSecurityContext Create() => new KerberosSecurityContext();
}
