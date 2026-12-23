using System.Security.Authentication;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.Extension;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Tsig.Extension;
using Ninlil.Dns.Server.Tsig.Gss;
using static Ninlil.Dns.Server.Tsig.Tests.GssTkeyTestClient;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     Sends wire messages through the query pipeline with a deterministic GSS acceptor. A
///     resolver records the verified update identity, and the client checks the signed replies.
/// </summary>
public sealed class GssTkeyPipelineTests : IAsyncLifetime
{
    private static readonly DnsName Key = DnsName.Parse("context.example");
    private static readonly DnsName Algorithm = DnsName.Parse("gss-tsig");
    private static readonly TkeyRecordDataCodec Codec = new();
    private readonly UpdateResolver updates = new();
    private ServiceProvider services;
    private DnsQueryProcessingPipeline pipeline;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        ConfigurationManager configuration = new();
        configuration["DnsServer:Tsig:Gss:Enable"] = "true";
        configuration["DnsServer:Pipeline:WorkerCount"] = "1";
        ServiceCollection registrations = new();
        registrations.AddLogging();
        registrations.AddSingleton<IEntityChangeNotifier, EntityChangeNotifier>();
        registrations.AddSingleton<ITsigKeyRepository>(
            new InMemoryTsigKeyRepository([new TsigKeyEntity { Name = "hmac.example" }])
        );
        registrations.AddSingleton<IGssSecurityContextFactory, AcceptorFactory>();
        registrations.AddNinlilDnsServerCore(configuration);
        registrations.AddNinlilDnsServerTsig(configuration);
        registrations.AddSingleton<IDnsQueryResolver>(updates);
        services = registrations.BuildServiceProvider();
        pipeline = services.GetRequiredService<DnsQueryProcessingPipeline>();
        await pipeline.StartAsync(default);
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await pipeline.StopAsync(default);
        await services.DisposeAsync();
    }

    /// <summary>Checks the negotiation response token, both MIC inputs, and the identity delivered to UPDATE.</summary>
    [Theory]
    [InlineData(DnsTransportProtocolEnum.Udp)]
    [InlineData(DnsTransportProtocolEnum.Tcp)]
    public async Task Exchange_FollowedBySignedUpdate_UsesTheEstablishedContext(
        DnsTransportProtocolEnum protocol
    )
    {
        DnsMessage first = await Send(Tkey(Key, [1]), protocol);
        Assert.Equal(new byte[] { 11 }, Answer(first).KeyData);
        Assert.Null(first.Tsig);

        DnsMessage final = await Send(Tkey(Key, [2]), protocol);
        Assert.Equal(new byte[] { 12 }, Answer(final).KeyData);
        VerifyReply(final, null);

        DnsMessage request = Signed(Update(), Key);
        DnsMessage accepted = await Send(request, protocol);
        Assert.Equal(DnsResponseCodeEnum.NoError, accepted.ResponseCode);
        Assert.True(updates.Signature.IsVerified);
        Assert.Equal("host@EXAMPLE.TEST", updates.Signature.Principal);
        VerifyReply(accepted, request.Tsig.Mac);

        request.Tsig.Mac[0] ^= 1;
        DnsMessage rejected = await Send(request, protocol);
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, rejected.ResponseCode);
        Assert.Equal(DnsResponseCodeEnum.BadKey, rejected.Tsig.Error);
        Assert.Empty(rejected.Tsig.Mac);
        Assert.Equal(1, updates.Calls);
    }

    /// <summary>Only the key's holder can delete it and its last reply still verifies with that key.</summary>
    [Fact]
    public async Task Delete_RequiresTheNamedContext_AndSignsItsFinalReply()
    {
        await Send(Tkey(Key, [2]));
        DnsName other = DnsName.Parse("other.example");
        await Send(Tkey(other, [2]));
        DnsMessage delete = Tkey(Key, [], TkeyModeEnum.KeyDeletion);
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, (await Send(delete)).ResponseCode);
        Assert.Equal(DnsResponseCodeEnum.Refused, (await Send(Signed(delete, other))).ResponseCode);

        delete = Signed(Tkey(Key, [], TkeyModeEnum.KeyDeletion), Key);
        DnsMessage closed = await Send(delete);
        Assert.Equal(DnsResponseCodeEnum.NoError, Answer(closed).Error);
        VerifyReply(closed, delete.Tsig.Mac);

        DnsMessage stale = await Send(Signed(Update(), Key));
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, stale.ResponseCode);
        Assert.Equal(DnsResponseCodeEnum.BadKey, stale.Tsig.Error);
        Assert.Equal(0, updates.Calls);
    }

    /// <summary>Checks the DNS error and TKEY error fields separately and prevents reusing occupied names.</summary>
    [Fact]
    public async Task Negotiate_InvalidOrConflictingRequest_ReturnsTheProtocolError()
    {
        DnsMessage missing = Tkey(Key, [2]);
        missing.AdditionalRecords.Clear();
        Assert.Equal(DnsResponseCodeEnum.FormatError, (await Send(missing)).ResponseCode);
        DnsMessage duplicate = Tkey(Key, [2]);
        duplicate.AdditionalRecords.Add(duplicate.AdditionalRecords[0]);
        Assert.Equal(DnsResponseCodeEnum.FormatError, (await Send(duplicate)).ResponseCode);
        Assert.Equal(
            DnsResponseCodeEnum.BadAlgorithm,
            Answer(await Send(Tkey(Key, [2], algorithm: DnsName.Parse("other")))).Error
        );
        Assert.Equal(
            DnsResponseCodeEnum.BadMode,
            Answer(await Send(Tkey(Key, [2], (TkeyModeEnum)99))).Error
        );
        Assert.Equal(
            DnsResponseCodeEnum.BadName,
            Answer(await Send(Tkey(DnsName.Parse("hmac.example"), [2]))).Error
        );
        Assert.Equal(DnsResponseCodeEnum.BadKey, Answer(await Send(Tkey(Key, [8]))).Error);

        // RFC 3645 §4.1.3 echoes the input TKEY when the established acceptor emits no token.
        DnsMessage complete = await Send(Tkey(Key, [3]));
        Assert.Equal(new byte[] { 3 }, Answer(complete).KeyData);
        VerifyReply(complete, null);
        Assert.Equal(DnsResponseCodeEnum.BadName, Answer(await Send(Tkey(Key, [2]))).Error);
    }

    /// <summary>A client can repeat a truncated negotiation step on TCP with the same name and input token.</summary>
    [Theory]
    [InlineData((byte)4)]
    [InlineData((byte)5)]
    public async Task Exchange_TruncatedUdpReply_AllowsTheSameStepOverTcp(byte marker)
    {
        DnsMessage udp = await Send(Tkey(Key, [marker]), DnsTransportProtocolEnum.Udp);
        Assert.True(udp.IsTruncated);
        Assert.Null(udp.Tsig);
        DnsMessage tcp = await Send(Tkey(Key, [marker]));
        Assert.Equal(
            1,
            (
                (AcceptorFactory)services.GetRequiredService<IGssSecurityContextFactory>()
            ).AcceptedLargeSteps
        );
        Assert.False(tcp.IsTruncated);
        Assert.Equal(900, Answer(tcp).KeyData.Length);
        if (marker == 4)
            VerifyReply(tcp, null);
        else
            Assert.Null(tcp.Tsig);
    }

    private static DnsMessage Update() =>
        new()
        {
            Id = 22,
            Opcode = DnsOpcodeEnum.Update,
            Questions =
            [
                new(DnsName.Parse("example"), DnsResourceRecordTypeEnum.Soa, DnsClassEnum.Internet),
            ],
        };

    private static TkeyRecordData Answer(DnsMessage message)
    {
        Assert.Equal(DnsResponseCodeEnum.NoError, message.ResponseCode);
        DnsResourceRecord record = Assert.Single(message.Answers);
        Assert.Equal(DnsResourceRecordTypeEnum.TKey, record.Type);
        Assert.Equal(DnsClassEnum.Any, record.Class);
        Assert.Equal(0u, record.TimeToLive);
        return (TkeyRecordData)Codec.Read(record.Data);
    }

    private static DnsMessage Signed(DnsMessage message, DnsName key)
    {
        ulong time = (ulong)DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        DnsTsigOptions Tsig(byte[] mac) =>
            new(key, Algorithm, time, 300, mac, message.Id, DnsResponseCodeEnum.NoError, []);
        byte[] digest = TsigCodec.BuildDigestInput(
            TsigDigestKindEnum.Request,
            DnsMessageWriter.Write(message),
            Tsig([]),
            null,
            null
        );
        message.Tsig = Tsig(SHA256.HashData(digest));
        return message;
    }

    private static void VerifyReply(DnsMessage message, byte[] priorMac)
    {
        DnsTsigOptions tsig = message.Tsig;
        Assert.NotNull(tsig);
        Assert.Equal(Key, tsig.KeyName);
        Assert.Equal(Algorithm, tsig.AlgorithmName);
        message.Tsig = null;
        // An answer to an unsigned TKEY has no request MAC field in the MIC input.
        byte[] digest = TsigCodec.BuildDigestInput(
            priorMac == null ? TsigDigestKindEnum.Request : TsigDigestKindEnum.FirstResponse,
            DnsMessageWriter.Write(message),
            tsig,
            priorMac,
            null
        );
        Assert.Equal(SHA256.HashData(digest), tsig.Mac);
    }

    private Task<DnsMessage> Send(
        DnsMessage request,
        DnsTransportProtocolEnum protocol = DnsTransportProtocolEnum.Tcp
    ) => SendAsync(pipeline, request, protocol);

    /// <summary>Records the checked request that reaches the resolver for a DNS UPDATE.</summary>
    private sealed class UpdateResolver : IDnsQueryResolver
    {
        /// <summary>Counts UPDATE requests that reach the query resolver.</summary>
        public int Calls { get; private set; }

        /// <summary>
        ///     Exposes the checked identity and transaction signature provided by the pipeline.
        /// </summary>
        public DnsTransactionSignature Signature { get; private set; }

        /// <summary>
        ///     Records the checked UPDATE and returns its response through the DNS pipeline.
        /// </summary>
        public ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken
        )
        {
            if (context.Request.Opcode != DnsOpcodeEnum.Update)
                return ValueTask.FromResult(DnsQueryResolution.NotHandled);
            Calls++;
            Signature = context.TransactionSignature;
            return ValueTask.FromResult(
                DnsQueryResolution.Handled(
                    new DnsMessage
                    {
                        Id = context.Request.Id,
                        Opcode = DnsOpcodeEnum.Update,
                        IsResponse = true,
                        Questions = [.. context.Request.Questions],
                    }
                )
            );
        }
    }

    /// <summary>Creates one independent fake acceptor for each negotiated key name.</summary>
    private sealed class AcceptorFactory : IGssSecurityContextFactory
    {
        // The Kerberos replay cache survives disposal of an individual acceptor.
        /// <summary>
        ///     Counts large tokens accepted across contexts to simulate a shared replay cache.
        /// </summary>
        public int AcceptedLargeSteps { get; set; }

        /// <summary>Issues an acceptor linked to the shared replay counter.</summary>
        public IGssSecurityContext Create() => new Acceptor(this);
    }

    /// <summary>Uses SHA-256 as a deterministic stand-in for the provider's message integrity operations.</summary>
    private sealed class Acceptor(AcceptorFactory factory) : IGssSecurityContext
    {
        /// <summary>Signals that the test peer completed negotiation.</summary>
        public bool IsComplete { get; private set; }

        /// <summary>Exposes the fixture identity only after negotiation completes.</summary>
        public string RemotePrincipal => IsComplete ? "host@EXAMPLE.TEST" : null;

        /// <summary>Supplies a provider expiry ten minutes from the current time.</summary>
        public DateTimeOffset? ExpiresAtUtc => DateTimeOffset.UtcNow.AddMinutes(10);

        /// <summary>
        ///     Returns configured continuation or final tokens and simulates rejection of a replay.
        /// </summary>
        public bool Step(byte[] token, out byte[] outToken)
        {
            if (token is [4] or [5])
            {
                if (++factory.AcceptedLargeSteps > 1)
                    throw new AuthenticationException();
                IsComplete = token[0] == 4;
                outToken = new byte[900];
                return IsComplete;
            }
            if (token is [1])
            {
                outToken = [11];
                return false;
            }
            if (token is not ([2] or [3]))
                throw new AuthenticationException();
            IsComplete = true;
            outToken = token[0] == 2 ? [12] : [];
            return true;
        }

        /// <summary>Computes the deterministic fixture MIC for a message.</summary>
        public byte[] GetMic(ReadOnlySpan<byte> message) => SHA256.HashData(message);

        /// <summary>Compares the supplied MIC with the fixture MIC for the message.</summary>
        public bool VerifyMic(ReadOnlySpan<byte> message, ReadOnlySpan<byte> mic) =>
            SHA256.HashData(message).AsSpan().SequenceEqual(mic);

        /// <summary>
        ///     Requires no resource cleanup because the provider is an in-memory test double.
        /// </summary>
        public void Dispose() { }
    }
}
