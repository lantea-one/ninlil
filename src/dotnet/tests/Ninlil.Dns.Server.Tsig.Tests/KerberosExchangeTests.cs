using Ninlil.Dns.Data.EngineHosts;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     Runs the production acceptor against a Kerberos client with a ticket from an isolated
///     KDC. Both peers run in the container so the test runner never needs a domain account.
/// </summary>
public sealed class KerberosExchangeTests
{
    /// <summary>Checks mutual integrity and a signed update from a command-line Kerberos client.</summary>
    [Fact]
    [Trait("Category", "RequiresDocker")]
    public async Task Step_WithATicketAndServiceKeytab_VerifiesIntegrityAndSignsAnUpdateReply()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(5));
        await using KerberosKdcHost kdc = new();
        string assembly = typeof(KerberosExchangeTests).Assembly.Location;
        // The isolated runner needs Ninlil's listener and resolver assemblies. The shared
        // ASP.NET runtime in the image supplies the framework assemblies.
        DirectoryInfo directory = new(Path.GetDirectoryName(assembly)!);
        await kdc.StartAsync(
            directory
                .EnumerateFiles("Ninlil.*.dll")
                .Append(new FileInfo(Path.ChangeExtension(assembly, ".runtimeconfig.json"))),
            timeout.Token
        );

        var result = await kdc.RunAsync(Path.GetFileName(assembly), timeout.Token);
        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Contains("Kerberos exchange verified", result.Stdout, StringComparison.Ordinal);
        Assert.Contains(
            "Authenticated DNS update verified",
            result.Stdout,
            StringComparison.Ordinal
        );
    }
}
