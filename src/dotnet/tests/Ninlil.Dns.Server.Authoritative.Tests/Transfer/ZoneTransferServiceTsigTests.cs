using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Authoritative.Transfer;
using Ninlil.Dns.Server.Tsig;
using Xunit;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Transfer;

/// <summary>
///     This class tests how <see cref="ZoneTransferService" /> answers signed transfer requests,
///     with the real TSIG service and zone cache on a shared <see cref="TsigTransferHost" />
///     (SQLite, no sockets): a failed signature gets a NOTAUTH whose TSIG record carries the error,
///     and a refusal after a good signature is itself signed. Replies are re-read from their wire
///     bytes so the TSIG offsets are the ones a receiver sees.
/// </summary>
public class ZoneTransferServiceTsigTests(TsigTransferFixture fixture)
    : IClassFixture<TsigTransferFixture>
{
    private readonly TsigTransferHost _host = fixture.Host;

    /// <summary>
    ///     Reports signature validation failure in one authenticated protocol error message.
    /// </summary>
    [Fact]
    public async Task CreateAxfrResponseAsync_ABadMac_YieldsOneNotAuthWithBadSigInTheTsigRecord()
    {
        string key = await _host.AddKeyAsync();
        (DnsMessage request, byte[] raw, int offset) = await _host.SignedQueryAsync(
            TsigTransferHost.ZoneName,
            DnsResourceRecordTypeEnum.Axfr,
            key
        );

        // Flipping the case of the first question letter keeps the message well formed but
        // changes the bytes the MAC covers.
        raw[13] ^= 0x20;
        request = DnsMessageReader.Read(raw, out offset);

        List<DnsMessage> messages = await _host.TransferAsync(request, raw, offset);

        DnsMessage reply = Assert.Single(messages);
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, reply.ResponseCode);
        Assert.NotNull(reply.Tsig);
        Assert.Equal(DnsResponseCodeEnum.BadVersionOrBadSignature, reply.Tsig.Error);
        Assert.Empty(reply.Tsig.Mac);
    }

    /// <summary>
    ///     Refuses the cluster-only key for zone transfer and reports the key error.
    /// </summary>
    [Fact]
    public async Task CreateAxfrResponseAsync_AClusterKey_YieldsNotAuthWithBadKeyInTheTsigRecord()
    {
        string key = await _host.AddKeyAsync(isClusterKey: true);

        // A cluster key cannot sign, so the request carries a TSIG record by hand. The key check
        // comes before the MAC check, so the MAC value does not matter.
        DnsMessage unsigned = new()
        {
            Id = 7,
            Opcode = DnsOpcodeEnum.Query,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse(TsigTransferHost.ZoneName),
                    DnsResourceRecordTypeEnum.Axfr,
                    DnsClassEnum.Internet
                ),
            },
            Tsig = new DnsTsigOptions(
                DnsName.Parse(key),
                DnsTsigOptions.HmacSha256AlgorithmName,
                (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                300,
                new byte[32],
                7,
                DnsResponseCodeEnum.NoError,
                []
            ),
        };
        byte[] raw = DnsMessageWriter.Write(unsigned);
        DnsMessage request = DnsMessageReader.Read(raw, out int offset);

        List<DnsMessage> messages = await _host.TransferAsync(request, raw, offset);

        DnsMessage reply = Assert.Single(messages);
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, reply.ResponseCode);
        Assert.Equal(DnsResponseCodeEnum.BadKey, reply.Tsig.Error);
    }

    /// <summary>Signs the refusal for an authenticated request to an unhosted zone.</summary>
    [Fact]
    public async Task CreateAxfrResponseAsync_AValidKeyForAnUnhostedZone_YieldsASignedRefused()
    {
        string key = await _host.AddKeyAsync();
        (DnsMessage request, byte[] raw, int offset) = await _host.SignedQueryAsync(
            "not-hosted.example.org",
            DnsResourceRecordTypeEnum.Axfr,
            key
        );

        List<DnsMessage> messages = await _host.TransferAsync(request, raw, offset);

        DnsMessage reply = Assert.Single(messages);
        Assert.Equal(DnsResponseCodeEnum.Refused, reply.ResponseCode);
        Assert.NotNull(reply.Tsig);
        Assert.Equal(DnsResponseCodeEnum.NoError, reply.Tsig.Error);

        byte[] replyBytes = DnsMessageWriter.Write(reply);
        DnsMessage reparsed = DnsMessageReader.Read(replyBytes, out int replyOffset);
        TsigVerificationResult result = await _host.WithTsigAsync(tsigService =>
            tsigService.VerifyResponseAsync(
                replyBytes,
                replyOffset,
                reparsed,
                request.Tsig.Mac,
                key
            )
        );

        Assert.True(result.IsValid, $"The REFUSED reply's TSIG failed with {result.Error}.");
    }

    /// <summary>
    ///     Refuses both requested transfer types when a valid key is absent from the zone's
    ///     allowlist.
    /// </summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.Axfr)]
    [InlineData(DnsResourceRecordTypeEnum.Ixfr)]
    public async Task CreateTransferResponseAsync_AValidKeyNotListedForTheZone_YieldsASignedRefused(
        DnsResourceRecordTypeEnum type
    )
    {
        string key = await _host.AddKeyAsync(bindTransfer: false);
        (DnsMessage request, byte[] raw, int offset) = await _host.SignedQueryAsync(
            TsigTransferHost.ZoneName,
            type,
            key
        );

        List<DnsMessage> messages = await _host.TransferAsync(request, raw, offset);

        await AssertSignedRefusedAsync(messages, request, key);
    }

    /// <summary>
    ///     Confirms an empty transfer allowlist does not permit any configured key.
    /// </summary>
    [Fact]
    public async Task CreateAxfrResponseAsync_AZoneWithEmptyKeyLists_RefusesEveryKey()
    {
        string key = await _host.AddKeyAsync();
        (DnsMessage request, byte[] raw, int offset) = await _host.SignedQueryAsync(
            TsigTransferHost.UnboundZoneName,
            DnsResourceRecordTypeEnum.Axfr,
            key
        );

        List<DnsMessage> messages = await _host.TransferAsync(request, raw, offset);

        await AssertSignedRefusedAsync(messages, request, key);
    }

    /// <summary>
    ///     Streams a successful multi-message response for a key that the zone allows.
    /// </summary>
    [Fact]
    public async Task CreateAxfrResponseAsync_AKeyListedForTheZone_Transfers()
    {
        string key = await _host.AddKeyAsync();
        (DnsMessage request, byte[] raw, int offset) = await _host.SignedQueryAsync(
            TsigTransferHost.ZoneName,
            DnsResourceRecordTypeEnum.Axfr,
            key
        );

        List<DnsMessage> messages = await _host.TransferAsync(request, raw, offset);

        Assert.True(messages.Count > 1);
        Assert.All(
            messages,
            message => Assert.Equal(DnsResponseCodeEnum.NoError, message.ResponseCode)
        );
    }

    private async Task AssertSignedRefusedAsync(
        List<DnsMessage> messages,
        DnsMessage request,
        string key
    )
    {
        DnsMessage reply = Assert.Single(messages);
        Assert.Equal(DnsResponseCodeEnum.Refused, reply.ResponseCode);
        Assert.NotNull(reply.Tsig);
        Assert.Equal(DnsResponseCodeEnum.NoError, reply.Tsig.Error);

        byte[] replyBytes = DnsMessageWriter.Write(reply);
        DnsMessage reparsed = DnsMessageReader.Read(replyBytes, out int replyOffset);
        TsigVerificationResult result = await _host.WithTsigAsync(tsigService =>
            tsigService.VerifyResponseAsync(
                replyBytes,
                replyOffset,
                reparsed,
                request.Tsig.Mac,
                key
            )
        );

        Assert.True(result.IsValid, $"The REFUSED reply's TSIG failed with {result.Error}.");
    }
}
