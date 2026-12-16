using Ninlil.Dns.Data.EngineHosts;
using Ninlil.Dns.Server.Tsig.Gss;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     Runs the production acceptor against a Kerberos client with a ticket from an isolated
///     KDC. Both peers run in the container so the test runner never needs a domain account.
/// </summary>
public sealed class KerberosExchangeTests
{
    /// <summary>Checks the authenticated principal and both directions of message integrity.</summary>
    [Fact]
    [Trait("Category", "RequiresDocker")]
    public async Task Step_WithATicketAndServiceKeytab_ExchangesAndChecksIntegrityTokens()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(5));
        await using KerberosKdcHost kdc = new();
        string assembly = typeof(KerberosExchangeTests).Assembly.Location;
        await kdc.StartAsync(
            [
                new FileInfo(assembly),
                new FileInfo(Path.ChangeExtension(assembly, ".runtimeconfig.json")),
                new FileInfo(typeof(IGssSecurityContext).Assembly.Location),
            ],
            timeout.Token
        );

        var result = await kdc.RunAsync(Path.GetFileName(assembly), timeout.Token);
        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Contains("Kerberos exchange verified", result.Stdout, StringComparison.Ordinal);
    }
}
