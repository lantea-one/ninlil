using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Forwarding.Clients;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.ClientProtocols.Tests;

/// <summary>
///     Exercises <see cref="TlsForwarderClient" /> against a live DoT resolver. The operating
///     system must trust its certificate. Ninlil's local test listener uses a self-signed
///     certificate, so it cannot cover this path. A failed lookup or connection fails the test.
/// </summary>
public sealed class TlsForwarderClientTests
{
    private static DnsMessage BuildQuery(ushort id, string name) =>
        new()
        {
            Id = id,
            Opcode = DnsOpcodeEnum.Query,
            RecursionDesired = true,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse(name),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
        };

    /// <summary>
    ///     A trusted resolver must return an answer with the caller's original message ID.
    /// </summary>
    [Fact]
    public async Task ForwardAsync_AgainstALiveDotResolver_ReturnsAValidatedAnswer()
    {
        TlsForwarderClient client = new();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));

        // Some runners can only reach a LAN resolver on TCP 853. Use its DNS name for both
        // address discovery and certificate validation, with no fallback on failure.
        string host = Environment.GetEnvironmentVariable("TEST_NINLIL_DOT_HOST");
        IPAddress address = IPAddress.Parse("1.1.1.1");
        if (host is null)
            host = "cloudflare-dns.com";
        else
            address = (
                await System.Net.Dns.GetHostAddressesAsync(
                    host,
                    System.Net.Sockets.AddressFamily.InterNetwork,
                    timeout.Token
                )
            ).First();

        UpstreamForwarderDefinition definition = new(
            UpstreamForwarderProtocolEnum.Tls,
            $"tls://{host}",
            address,
            853,
            TlsHostName: host
        );

        DnsMessage response = await client.ForwardAsync(
            definition,
            BuildQuery(1, "example.com."),
            timeout.Token
        );

        Assert.Equal(1, response.Id);
        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.NotEmpty(response.Answers);
    }
}
