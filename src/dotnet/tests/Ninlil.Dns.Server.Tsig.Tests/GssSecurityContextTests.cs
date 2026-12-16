using System.Net.Security;
using System.Security.Authentication;
using Ninlil.Dns.Server.Tsig.Gss;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     Uses the platform's Kerberos acceptor to test the context lifecycle without a KDC.
/// </summary>
public sealed class GssSecurityContextTests
{
    /// <summary>
    ///     Checks that unauthenticated contexts cannot expose an identity or use MIC operations.
    /// </summary>
    [Fact]
    public void Create_BeforeAuthentication_DisallowsMicOperations()
    {
        using IGssSecurityContext context = new KerberosSecurityContextFactory().Create();

        Assert.False(context.IsComplete);
        Assert.Null(context.RemotePrincipal);
        Assert.Throws<InvalidOperationException>(() => context.GetMic([1]));
        Assert.Throws<InvalidOperationException>(() => context.VerifyMic([1], [1]));
    }

    /// <summary>
    ///     Checks that the native acceptor rejects an incomplete token and the exchange stays closed.
    /// </summary>
    [Fact]
    public void Step_WithMalformedToken_RejectsTheExchangeAndDisallowsReuse()
    {
        using IGssSecurityContext context = new KerberosSecurityContextFactory().Create();
        byte[] malformedToken = [0x60, 0x01, 0x00];

        AuthenticationException failure = Assert.Throws<AuthenticationException>(() =>
            context.Step(malformedToken, out _)
        );

        if (OperatingSystem.IsWindows())
        {
            // SSPI can parse this invalid token with its default inbound credential. An unsupported
            // provider or a credential acquisition failure cannot satisfy the Windows check.
            Assert.Contains(
                NegotiateAuthenticationStatusCode.InvalidToken.ToString(),
                failure.Message
            );
        }

        Assert.False(context.IsComplete);
        Assert.Null(context.RemotePrincipal);
        Assert.Throws<InvalidOperationException>(() => context.Step(malformedToken, out _));
        Assert.Throws<InvalidOperationException>(() => context.GetMic([1]));
        Assert.Throws<InvalidOperationException>(() => context.VerifyMic([1], [1]));
    }

    /// <summary>
    ///     Checks that disposing a context twice leaves it unusable without affecting a peer exchange.
    /// </summary>
    [Fact]
    public void Dispose_WithSeparateContexts_ClosesOnlyTheDisposedContext()
    {
        KerberosSecurityContextFactory factory = new();
        using IGssSecurityContext closed = factory.Create();
        using IGssSecurityContext active = factory.Create();

        closed.Dispose();
        closed.Dispose();

        Assert.False(closed.IsComplete);
        Assert.Null(closed.RemotePrincipal);
        Assert.Throws<ObjectDisposedException>(() => closed.Step([1], out _));
        Assert.Throws<ObjectDisposedException>(() => closed.GetMic([1]));
        Assert.Throws<ObjectDisposedException>(() => closed.VerifyMic([1], [1]));
        Assert.Throws<InvalidOperationException>(() => active.GetMic([1]));
    }
}
