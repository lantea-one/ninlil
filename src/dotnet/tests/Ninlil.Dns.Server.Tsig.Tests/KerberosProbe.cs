using System.Buffers;
using System.Net.Security;
using Ninlil.Dns.Server.Tsig.Gss;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     The test assembly doubles as a small process for the KDC fixture. Running it directly
///     exercises the native GSS provider without changing the xUnit process's credentials.
/// </summary>
internal static class KerberosProbe
{
    /// <summary>Checks mutual authentication and integrity with the Kerberos clients inside the fixture.</summary>
    public static async Task Main(string[] args)
    {
        // Running the test assembly directly outside the KDC must not use a developer's tickets.
        if (args is not ["--kerberos-probe"])
            return;

        Exchange("Kerberos");
        Exchange("Negotiate");
        MitKerberosProbe.Verify();
        await KerberosUpdateProbe.RunAsync();
        Console.WriteLine("Kerberos exchange verified");
    }

    private static void Exchange(string package)
    {
        using NegotiateAuthentication client = new(
            new NegotiateAuthenticationClientOptions
            {
                Package = package,
                TargetName = "DNS/dns.ninlil.test",
                RequireMutualAuthentication = true,
                RequiredProtectionLevel = ProtectionLevel.Sign,
            }
        );
        using IGssSecurityContext server = new KerberosSecurityContextFactory().Create();

        byte[] request = client.GetOutgoingBlob(ReadOnlySpan<byte>.Empty, out var status);
        if (
            status != NegotiateAuthenticationStatusCode.ContinueNeeded
            || request is not { Length: > 0 }
        )
            throw new InvalidOperationException(
                $"Kerberos did not produce a client token ({status})."
            );

        if (
            !server.Step(request, out byte[] reply)
            || !server.IsComplete
            || reply is not { Length: > 0 }
        )
            throw new InvalidOperationException(
                "The acceptor did not complete mutual authentication."
            );

        client.GetOutgoingBlob(reply, out status);
        if (
            status != NegotiateAuthenticationStatusCode.Completed
            || !client.IsAuthenticated
            || !client.IsMutuallyAuthenticated
            || client.Package != "Kerberos"
            || !client.IsSigned
        )
            throw new InvalidOperationException(
                $"The client did not authenticate the server ({status})."
            );
        if (server.RemotePrincipal != "tester@NINLIL.TEST")
            throw new InvalidOperationException(
                "The acceptor did not identify the test principal."
            );

        ReadOnlySpan<byte> message = "Ninlil integrity test"u8;
        ArrayBufferWriter<byte> mic = new();
        client.ComputeIntegrityCheck(message, mic);
        if (mic.WrittenCount == 0 || !server.VerifyMic(message, mic.WrittenSpan))
            throw new InvalidOperationException("The acceptor rejected the client's MIC.");
        if (!client.VerifyIntegrityCheck(message, server.GetMic(message)))
            throw new InvalidOperationException("The client rejected the acceptor's MIC.");

        // A fresh MIC has its own sequence number so replay detection cannot mask a bad checksum.
        mic.Clear();
        client.ComputeIntegrityCheck(message, mic);
        byte[] damaged = mic.WrittenSpan.ToArray();
        damaged[^1] ^= 1;
        if (server.VerifyMic(message, damaged))
            throw new InvalidOperationException("The acceptor accepted a damaged MIC.");
    }
}
