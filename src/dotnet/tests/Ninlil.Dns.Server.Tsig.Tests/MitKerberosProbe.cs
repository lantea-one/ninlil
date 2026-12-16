using System.Diagnostics;
using System.Globalization;
using System.Security.Authentication;
using Ninlil.Dns.Server.Tsig.Gss;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>Exercises explicit native acceptor credentials in the private Kerberos test realm.</summary>
internal static class MitKerberosProbe
{
    private const string Keytab = "/run/dns.keytab";
    private const string Service = "DNS/dns.ninlil.test@NINLIL.TEST";

    /// <summary>Checks the native provider's identity, expiry and replay detection with both token formats.</summary>
    public static void Verify()
    {
        foreach (string package in new[] { "Kerberos", "Negotiate" })
        {
            Exchange(package);
            RejectCredential(package, "/run/missing.keytab", Service);
            RejectCredential(package, Keytab, "DNS/other.ninlil.test@NINLIL.TEST");
            RejectCredential(package, "/run/tester.keytab", Service);
        }
    }

    private static void Exchange(string package)
    {
        using MitKerberosInitiator client = new(package == "Negotiate", Service);
        using IGssSecurityContext server = new MitGssSecurityContextFactory(
            Keytab,
            Service
        ).Create();
        byte[] token = client.Step([]);
        for (int step = 0; step < 10 && token is { Length: > 0 }; step++)
        {
            server.Step(token, out byte[] output);
            if (output.Length == 0)
                break;
            token = client.Step(output);
        }
        if (
            !client.Complete
            || !server.IsComplete
            || server.RemotePrincipal != "tester@NINLIL.TEST"
        )
            throw new InvalidOperationException(
                $"The native acceptor did not establish {package}."
            );

        VerifyExpiry(server.ExpiresAtUtc);

        byte[] message = "signed DNS message"u8.ToArray();
        byte[] mic = client.Sign(message);
        if (!server.VerifyMic(message, mic) || server.VerifyMic(message, mic))
            throw new InvalidOperationException(
                "The native acceptor did not enforce peer MIC replay detection."
            );
        if (!client.Verify(message, server.GetMic(message)))
            throw new InvalidOperationException("The client rejected the native acceptor MIC.");
        byte[] corrupt = client.Sign(message);
        corrupt[^1] ^= 1;
        if (server.VerifyMic(message, corrupt))
            throw new InvalidOperationException("The native acceptor accepted a damaged MIC.");
    }

    private static void VerifyExpiry(DateTimeOffset? expiry)
    {
        // Inside the private realm, the service ticket in the client's cache provides an
        // independent deadline for the established acceptor, to the nearest second.
        using Process klist = Process.Start(
            new ProcessStartInfo("klist")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                Environment = { ["LC_ALL"] = "C", ["TZ"] = "UTC" },
            }
        );
        string listing = klist.StandardOutput.ReadToEnd();
        klist.WaitForExit();
        string line = listing
            .Split('\n')
            .First(value =>
                char.IsAsciiDigit(value.FirstOrDefault())
                && value.TrimEnd().EndsWith(Service, StringComparison.Ordinal)
            );
        string[] fields = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5)
            throw new InvalidOperationException($"Unexpected private realm ticket listing: {line}");
        DateTimeOffset end = DateTimeOffset.ParseExact(
            fields[2] + " " + fields[3],
            "MM/dd/yy HH:mm:ss",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal
        );
        if (
            klist.ExitCode != 0
            || expiry is null
            || expiry <= DateTimeOffset.UtcNow
            || expiry > end
            || (end - expiry.Value).TotalSeconds > 2
            || expiry > DateTimeOffset.UtcNow.AddMinutes(2)
        )
            throw new InvalidOperationException(
                $"Service ticket ends at {end:O}, native context at {expiry:O}."
            );
    }

    private static void RejectCredential(string package, string keytab, string service)
    {
        // The container has a valid process-default keytab. An explicit invalid selector still has to fail.
        using MitKerberosInitiator client = new(package == "Negotiate", Service);
        using IGssSecurityContext server = new MitGssSecurityContextFactory(
            keytab,
            service
        ).Create();
        byte[] request = client.Step([]);
        try
        {
            server.Step(request, out _);
        }
        catch (AuthenticationException) when (!server.IsComplete && server.RemotePrincipal is null)
        {
            return;
        }
        throw new InvalidOperationException("The native acceptor used an unintended credential.");
    }
}
