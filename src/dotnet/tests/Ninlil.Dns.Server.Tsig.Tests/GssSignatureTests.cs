using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Tsig.Gss;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     Exercises pipeline verification and reply signing with a manual clock and a fake GSS
///     context. Its MIC is a hash of the supplied digest input so the tests can check the bytes.
/// </summary>
public sealed class GssSignatureTests : IClassFixture<TsigServiceTestFixture>, IDisposable
{
    private static readonly DnsName Key = DnsName.Parse("session.example.");
    private static readonly DnsName Algorithm = DnsName.Parse("gss-tsig.");
    private const ushort OriginalId = 123;
    private readonly ManualTimeProvider clock = new(DateTimeOffset.FromUnixTimeSeconds(1750000000));
    private readonly GssContextStore store;
    private readonly ServiceProvider services;
    private readonly TsigTransactionSignatureService adapter;

    /// <summary>Supplies an isolated context store and the ordinary TSIG services to the adapter.</summary>
    public GssSignatureTests(TsigServiceTestFixture fixture)
    {
        store = new GssContextStore(new Factory(), clock, 2, NullLogger<GssContextStore>.Instance);
        services = new ServiceCollection()
            .AddSingleton(store)
            .AddSingleton<TimeProvider>(clock)
            .AddSingleton(fixture.Services.GetRequiredService<ITsigService>())
            .AddSingleton(fixture.Services.GetRequiredService<TsigKeyLookupCache>())
            .AddOptions()
            .BuildServiceProvider();
        adapter = ActivatorUtilities.CreateInstance<TsigTransactionSignatureService>(services);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        store.Dispose();
        services.Dispose();
    }

    /// <summary>
    ///     Checks that a verified reply includes the request MIC and uses the original DNS ID.
    /// </summary>
    [Fact]
    public async Task VerifyAsync_ValidRequest_SignsTheReplyOverTheRequestMicAndOriginalId()
    {
        using GssReplyLease initial = store.Step(Key, [1]).Lease;
        DnsQueryContext query = Request(Key, age: 0);
        DnsTransactionSignature verified = await adapter.VerifyAsync(query);
        using IDisposable lease = verified.SigningLease;
        Assert.True(verified.IsVerified);
        Assert.Equal("host@EXAMPLE", verified.Principal);
        Assert.True(store.Retire(initial));
        DnsMessage original = new() { Id = query.Request.Id, IsResponse = true };
        DnsMessage signed = await adapter.SignAsync(original, verified);
        Assert.Null(original.Tsig);
        Assert.Equal(OriginalId, signed.Tsig.OriginalId);
        AssertMic(signed, query.Request.Tsig.Mac);
        Assert.True(adapter.GetSignatureLength(verified) >= TsigLength(signed));
    }

    /// <summary>
    ///     Checks that the final key negotiation response omits the request MAC field for an unsigned
    ///     query.
    /// </summary>
    [Fact]
    public async Task SignAsync_FinalTkeyReplyToUnsignedQuery_OmitsTheEntireRequestMacField()
    {
        using GssReplyLease lease = store.Step(Key, [1]).Lease;
        DnsTsigOptions synthetic = new(Key, Algorithm, 0, 0, null, OriginalId, 0, []);
        DnsTransactionSignature signature = new(Key.ToString(), true, 0, synthetic)
        {
            Principal = lease.Principal,
            SigningLease = lease,
        };
        DnsMessage signed = await adapter.SignAsync(
            new DnsMessage { Id = OriginalId, IsResponse = true },
            signature
        );
        AssertMic(signed, null);
        Assert.True(adapter.GetSignatureLength(signature) >= TsigLength(signed));
    }

    /// <summary>
    ///     Checks that authentication of a stale message permits a signed time error carrying the
    ///     server clock.
    /// </summary>
    [Fact]
    public async Task VerifyAsync_AuthenticRequestOutsideFudge_SignsBadTimeWithServerTime()
    {
        using GssReplyLease initial = store.Step(Key, [1]).Lease;
        DnsQueryContext query = Request(Key, age: 301);
        DnsTransactionSignature outcome = await adapter.VerifyAsync(query);
        using IDisposable lease = outcome.SigningLease;
        Assert.False(outcome.IsVerified);
        Assert.Null(outcome.Principal);
        Assert.Equal(DnsResponseCodeEnum.BadTime, outcome.Error);

        DnsMessage response = await adapter.SignAsync(
            new DnsMessage { IsResponse = true, Id = query.Request.Id },
            outcome
        );
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, response.ResponseCode);
        Assert.Equal(DnsResponseCodeEnum.BadTime, response.Tsig.Error);
        Assert.Equal(query.Request.Tsig.TimeSigned, response.Tsig.TimeSigned);
        Assert.Equal(query.Request.Tsig.Fudge, response.Tsig.Fudge);
        byte[] seconds = new byte[8];
        BinaryPrimitives.WriteInt64BigEndian(seconds, clock.GetUtcNow().ToUnixTimeSeconds());
        Assert.Equal(seconds[2..], response.Tsig.OtherData);
        AssertMic(response, query.Request.Tsig.Mac);
        Assert.True(adapter.GetSignatureLength(outcome) >= TsigLength(response));
    }

    /// <summary>
    ///     Checks that unknown keys and invalid MICs receive unsigned BADKEY error responses.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifyAsync_UnknownKeyOrDamagedMic_AnswersUnsignedBadKey(bool known)
    {
        using GssReplyLease initial = store.Step(Key, [1]).Lease;
        DnsQueryContext query = Request(
            known ? Key : DnsName.Parse("unknown"),
            age: 301,
            damage: known
        );
        DnsTransactionSignature outcome = await adapter.VerifyAsync(query);
        Assert.False(outcome.IsVerified);
        Assert.Null(outcome.SigningLease);
        Assert.Null(outcome.Principal);
        Assert.Equal(DnsResponseCodeEnum.BadKey, outcome.Error);
        DnsMessage signed = await adapter.SignAsync(
            new DnsMessage { Id = query.Request.Id, IsResponse = true },
            outcome
        );
        Assert.Equal(DnsResponseCodeEnum.BadKey, signed.Tsig.Error);
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, signed.ResponseCode);
        Assert.Empty(signed.Tsig.Mac);
        Assert.Equal(TsigLength(signed), adapter.GetSignatureLength(outcome));
    }

    private DnsQueryContext Request(DnsName key, int age, bool damage = false)
    {
        DnsMessage request = new() { Id = OriginalId };
        DnsTsigOptions variables = new(
            key,
            Algorithm,
            (ulong)(clock.GetUtcNow().ToUnixTimeSeconds() - age),
            77,
            [],
            OriginalId,
            0,
            []
        );
        byte[] mic = SHA256.HashData([
            .. DnsMessageWriter.Write(request),
            .. TsigCodec.BuildVariables(variables),
        ]);
        if (damage)
            mic[0] ^= 1;
        request.Tsig = new(
            key,
            Algorithm,
            variables.TimeSigned,
            variables.Fudge,
            mic,
            OriginalId,
            0,
            []
        );
        // A forwarding hop may replace the wire header ID after signing (RFC 8945 §4.3.2).
        request.Id++;
        byte[] wire = DnsMessageWriter.Write(request);
        return new(
            DnsMessageReader.Read(wire, out int offset),
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            clock.GetUtcNow(),
            wire,
            offset
        );
    }

    private static void AssertMic(DnsMessage response, byte[] requestMic)
    {
        byte[] wire = DnsMessageWriter.Write(response);
        DnsMessageReader.Read(wire, out int offset);
        byte[] unsigned = TsigCodec.ExtractSignedMessageBytes(
            wire,
            offset,
            response.Tsig.OriginalId
        );
        // RFC 8945 §4.3.1 and RFC 3645 §4.1.3. A signed request adds its length and MAC.
        byte[] prefix = requestMic is null
            ? []
            : [(byte)(requestMic.Length >> 8), (byte)requestMic.Length, .. requestMic];
        Assert.Equal(
            SHA256.HashData([.. prefix, .. unsigned, .. TsigCodec.BuildVariables(response.Tsig)]),
            response.Tsig.Mac
        );
    }

    private static int TsigLength(DnsMessage message)
    {
        byte[] wire = DnsMessageWriter.Write(message);
        DnsMessageReader.Read(wire, out int offset);
        return wire.Length - offset;
    }

    /// <summary>Issues a fresh test acceptor for a one-step exchange.</summary>
    private sealed class Factory : IGssSecurityContextFactory
    {
        /// <summary>
        ///     Creates a deterministic provider context for testing GSS transaction signatures.
        /// </summary>
        public IGssSecurityContext Create() => new Context();
    }

    /// <summary>Produces a reproducible MIC so tests can inspect the digest construction.</summary>
    private sealed class Context : IGssSecurityContext
    {
        /// <summary>Reports whether the fake provider has accepted a negotiation token.</summary>
        public bool IsComplete { get; private set; }

        /// <summary>Exposes the fixed fixture principal for the authenticated context.</summary>
        public string RemotePrincipal => IsComplete ? "host@EXAMPLE" : null;

        /// <summary>Supplies the fixture provider lifetime to the context store.</summary>
        public DateTimeOffset? ExpiresAtUtc => DateTimeOffset.FromUnixTimeSeconds(1750001000);

        /// <summary>
        ///     Completes the fake negotiation without generating a response token.
        /// </summary>
        public bool Step(byte[] token, out byte[] outToken)
        {
            outToken = [];
            return IsComplete = true;
        }

        /// <summary>
        ///     Returns a deterministic MIC so the test can compare the message passed to signing.
        /// </summary>
        public byte[] GetMic(ReadOnlySpan<byte> message) => SHA256.HashData(message);

        /// <summary>Checks the supplied bytes against the deterministic fixture MIC.</summary>
        public bool VerifyMic(ReadOnlySpan<byte> message, ReadOnlySpan<byte> mic) =>
            mic.SequenceEqual(GetMic(message));

        /// <summary>Disposes the fake context, which holds no native resource.</summary>
        public void Dispose() { }
    }
}
