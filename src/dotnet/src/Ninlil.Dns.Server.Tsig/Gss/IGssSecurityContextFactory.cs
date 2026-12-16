// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Gss;

/// <summary>
///     Creates a security context for each GSS-TSIG negotiation so that exchanges can advance
///     independently.
/// </summary>
public interface IGssSecurityContextFactory
{
    /// <summary>
    ///     Creates a fresh acceptor context. The caller owns and disposes it.
    /// </summary>
    IGssSecurityContext Create();
}
