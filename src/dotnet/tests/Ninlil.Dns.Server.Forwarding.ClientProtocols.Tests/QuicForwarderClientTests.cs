using System.Net;
using System.Net.Quic;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Forwarding.Clients;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.ClientProtocols.Tests;

/// <summary>
///     Exercises <see cref="QuicForwarderClient" /> against AdGuard's live DoQ resolver on
///     UDP 8853 so networks that restrict outbound DNS on port 853 can run the test. It needs
///     internet access and the operating system's trust store, like <see cref="TlsForwarderClientTests" />.
/// </summary>
public sealed class QuicForwarderClientTests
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
    public async Task ForwardAsync_AgainstAPublicDoqResolver_ReturnsAValidatedAnswer()
    {
        if (!QuicConnection.IsSupported)
        {
            // libmsquic (and, on Linux, OpenSSL) is a native dependency outside the .NET runtime,
            // so its absence is an environment gap, not a code bug.
            return;
        }

        QuicForwarderClient client = new();

        UpstreamForwarderDefinition definition = new(
            UpstreamForwarderProtocolEnum.Quic,
            "quic://dns.adguard-dns.com:8853",
            IPAddress.Parse("94.140.14.14"),
            8853,
            TlsHostName: "dns.adguard-dns.com"
        );

        DnsMessage response = await client.ForwardAsync(
            definition,
            BuildQuery(1, "example.com."),
            new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token
        );

        Assert.Equal(1, response.Id);
        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.NotEmpty(response.Answers);
    }
}
