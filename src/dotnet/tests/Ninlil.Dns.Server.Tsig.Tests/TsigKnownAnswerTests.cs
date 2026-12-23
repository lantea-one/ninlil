using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Tsig.Options;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     This class checks <see cref="TsigCodec" />, <see cref="TsigAlgorithm" /> and
///     <see cref="TsigService" /> against known-answer vectors made by dnspython and by a BIND server run as a black box
///     (<c>Vectors/tsig-vectors.json</c>, see the README next to it). The tests only read the
///     vectors. The service runs on an in-memory key repository and a manual clock set to each
///     vector's Time Signed, so no test depends on the wall clock or a database.
///     <para>
///         The sign tests first build each message with Ninlil's own types and require the unsigned
///         bytes to equal the vector's; a mismatch there means the writer differs from the other
///         implementation, not the MAC code.
///     </para>
/// </summary>
public class TsigKnownAnswerTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly Dictionary<string, Vector> Vectors = LoadVectors();

    private static readonly DnsName Example = DnsName.Parse("example.");

    /// <summary>
    ///     This class is one entry of <c>tsig-vectors.json</c>.
    /// </summary>
    public sealed class Vector
    {
        /// <summary>Identifies the named fixture case.</summary>
        public string Id { get; set; }

        /// <summary>Records the provenance of the captured or constructed vector.</summary>
        public string Source { get; set; }

        /// <summary>
        ///     Classifies the transaction case used to select the calculation inputs.
        /// </summary>
        public string Kind { get; set; }

        /// <summary>Supplies the TSIG owner name.</summary>
        public string KeyName { get; set; }

        /// <summary>Supplies the TSIG algorithm identifier.</summary>
        public string Algorithm { get; set; }

        /// <summary>Stores the fixture key bytes in base64 form.</summary>
        public string SecretBase64 { get; set; }

        /// <summary>Supplies the signature timestamp in Unix seconds.</summary>
        public ulong TimeSigned { get; set; }

        /// <summary>
        ///     Supplies the allowed difference from the signature timestamp in seconds.
        /// </summary>
        public ushort Fudge { get; set; }

        /// <summary>Supplies the DNS message ID carried in the TSIG record.</summary>
        public ushort OriginalId { get; set; }

        /// <summary>Stores the unsigned message bytes as hexadecimal.</summary>
        public string UnsignedHex { get; set; }

        /// <summary>Stores the complete wire message as hexadecimal.</summary>
        public string WireHex { get; set; }

        /// <summary>Stores the expected MAC as hexadecimal.</summary>
        public string MacHex { get; set; }

        /// <summary>Stores the request MAC for a response vector as hexadecimal.</summary>
        public string RequestMacHex { get; set; }

        /// <summary>Stores the preceding MAC for a continuation in hexadecimal.</summary>
        public string PriorMacHex { get; set; }

        /// <summary>Stores the unsigned intermediate messages in transmission order.</summary>
        public List<string> UnsignedMessagesHex { get; set; }

        /// <summary>Decodes the base64 fixture secret into key bytes.</summary>
        public byte[] Secret => Convert.FromBase64String(SecretBase64);

        /// <summary>Decodes the hexadecimal wire message into bytes.</summary>
        public byte[] Wire => Convert.FromHexString(WireHex);
    }

    private static Dictionary<string, Vector> LoadVectors()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Vectors", "tsig-vectors.json");
        List<Vector> list = JsonSerializer.Deserialize<List<Vector>>(
            File.ReadAllText(path),
            JsonOptions
        );

        return list.ToDictionary(vector => vector.Id);
    }

    /// <summary>
    ///     This method lists the ids of every vector that carries a TSIG record.
    /// </summary>
    public static IEnumerable<object[]> SignedVectorIds() =>
        Vectors
            .Values.Where(vector => vector.Kind != "unsigned")
            .Select(v => new object[] { v.Id });

    /// <summary>Keeps TSIG options fixed for tests that advance only the fixture clock.</summary>
    private sealed class FixedOptionsMonitor(TsigServiceOptions value)
        : IOptionsMonitor<TsigServiceOptions>
    {
        /// <summary>Returns the fixed options instance.</summary>
        public TsigServiceOptions CurrentValue => value;

        /// <summary>Returns the same options regardless of the options name.</summary>
        public TsigServiceOptions Get(string name) => value;

        /// <summary>
        ///     Returns no change subscription because the fixture options never change.
        /// </summary>
        public IDisposable OnChange(Action<TsigServiceOptions, string> listener) => null;
    }

    /// <summary>
    ///     This class bundles a <see cref="TsigService" /> with the pieces a test needs to inspect.
    /// </summary>
    private sealed class Harness
    {
        /// <summary>
        ///     Holds the in-memory rows that the fixture can mutate between lookups.
        /// </summary>
        public List<TsigKeyEntity> Keys { get; } = [];

        /// <summary>Supplies the test key store for reads and injected failures.</summary>
        public InMemoryTsigKeyRepository Repository { get; }

        /// <summary>Exposes the fixture cache and its change signaling.</summary>
        public TsigKeyCacheHost CacheHost { get; }

        /// <summary>Controls time for signature verification and cache lifetime tests.</summary>
        public ManualTimeProvider Clock { get; }

        /// <summary>Exposes the transaction signature service wired to the fixture.</summary>
        public TsigService Service { get; }

        /// <summary>Protects fixture key material using ephemeral keys.</summary>
        public TsigSecretProtector Protector { get; }

        /// <summary>Wires the service and its key cache to a shared test clock.</summary>
        public Harness(DateTimeOffset now)
        {
            Repository = new InMemoryTsigKeyRepository(Keys);
            Clock = new ManualTimeProvider(now);
            Protector = new TsigSecretProtector(new EphemeralDataProtectionProvider());
            CacheHost = new TsigKeyCacheHost(Repository, Clock);
            Service = new TsigService(
                Protector,
                new FixedOptionsMonitor(new TsigServiceOptions()),
                CacheHost.Cache,
                Clock
            );
        }

        /// <summary>
        ///     Protects a fixture secret and appends the configured key to the test store.
        /// </summary>
        public TsigKeyEntity AddKey(
            string name,
            string algorithm,
            byte[] secret,
            Action<TsigKeyEntity> configure = null
        )
        {
            TsigKeyEntity key = new()
            {
                Id = Guid.NewGuid(),
                Name = name,
                AlgorithmName = algorithm,
                SecretEncrypted = Protector.Protect(secret),
            };
            configure?.Invoke(key);
            Keys.Add(key);

            return key;
        }
    }

    private static DateTimeOffset At(ulong unixSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds((long)unixSeconds);

    /// <summary>
    ///     This method builds a harness for a vector with its key stored. The key name is stored
    ///     as the message spells it (mixed case kept) or, with <paramref name="lowercase" />, as the
    ///     key API stores it. The clock starts at the vector's Time Signed.
    /// </summary>
    private static Harness CreateHarness(Vector vector, bool lowercase = false)
    {
        Harness harness = new(At(vector.TimeSigned));

        // A vector's wire form carries the key name in lowercase even when the signer was given
        // a mixed-case one, so the exact-text row is stored as the message spells it.
        DnsMessage message = DnsMessageReader.Read(vector.Wire, out _);
        string name = message.Tsig.KeyName.ToString().TrimEnd('.');
        harness.AddKey(
            lowercase ? name.ToLowerInvariant() : name,
            lowercase ? vector.Algorithm + "." : vector.Algorithm,
            vector.Secret
        );

        return harness;
    }

    private static TsigDigestKindEnum DigestKind(Vector vector) =>
        vector.Kind switch
        {
            "request" => TsigDigestKindEnum.Request,
            "first-response" or "badtime-response" => TsigDigestKindEnum.FirstResponse,
            _ => TsigDigestKindEnum.Continuation,
        };

    private static byte[] ChainMac(Vector vector) =>
        vector.RequestMacHex is not null ? Convert.FromHexString(vector.RequestMacHex)
        : vector.PriorMacHex is not null ? Convert.FromHexString(vector.PriorMacHex)
        : null;

    private static List<byte[]> UnsignedMessages(Vector vector) =>
        (vector.UnsignedMessagesHex ?? []).Select(Convert.FromHexString).ToList();

    /// <summary>Compares each computed codec digest with its recorded known answer.</summary>
    [Theory]
    [MemberData(nameof(SignedVectorIds))]
    public void Codec_DigestOfEveryVector_EqualsTheRecordedMac(string id)
    {
        Vector vector = Vectors[id];
        byte[] wire = vector.Wire;
        DnsMessage message = DnsMessageReader.Read(wire, out int tsigOffset);

        byte[] messageBytes = TsigCodec.ExtractSignedMessageBytes(
            wire,
            tsigOffset,
            message.Tsig.OriginalId
        );
        Assert.Equal(Convert.FromHexString(vector.UnsignedHex), messageBytes);

        byte[] digestInput = TsigCodec.BuildDigestInput(
            DigestKind(vector),
            messageBytes,
            message.Tsig,
            ChainMac(vector),
            UnsignedMessages(vector)
        );
        byte[] mac = TsigAlgorithm.Find(vector.Algorithm).ComputeMac(vector.Secret, digestInput);

        Assert.Equal(vector.MacHex, Convert.ToHexStringLower(mac));
        Assert.Equal(vector.MacHex, Convert.ToHexStringLower(message.Tsig.Mac));
    }

    /// <summary>
    ///     Verifies each signed known-answer vector using the fixture keys and clock.
    /// </summary>
    [Theory]
    [MemberData(nameof(SignedVectorIds))]
    public async Task Verify_EveryVector_Succeeds(string id)
    {
        Vector vector = Vectors[id];

        foreach (bool lowercase in new[] { false, true })
        {
            Harness harness = CreateHarness(vector, lowercase);
            TsigVerificationResult result = await VerifyAsync(harness, vector);

            Assert.True(result.IsValid, $"{id} (lowercase key: {lowercase}): {result.Error}");
        }
    }

    private static async Task<TsigVerificationResult> VerifyAsync(Harness harness, Vector vector)
    {
        byte[] wire = vector.Wire;
        DnsMessage message = DnsMessageReader.Read(wire, out int tsigOffset);

        return vector.Kind switch
        {
            "request" => await harness.Service.VerifyAsync(wire, tsigOffset, message),
            "continuation" => await harness.Service.VerifyContinuationAsync(
                wire,
                tsigOffset,
                message,
                ChainMac(vector),
                UnsignedMessages(vector),
                vector.KeyName
            ),
            _ => await harness.Service.VerifyResponseAsync(
                wire,
                tsigOffset,
                message,
                ChainMac(vector),
                vector.KeyName
            ),
        };
    }

    /// <summary>
    ///     Checks that verification uses the vector's original ID when the wire header ID differs.
    /// </summary>
    [Fact]
    public async Task Verify_V3WithARewrittenHeaderId_RestoresTheOriginalId()
    {
        Vector vector = Vectors["V3"];
        DnsMessage message = DnsMessageReader.Read(vector.Wire, out _);

        Assert.Equal((ushort)0xBEEF, message.Id);
        Assert.Equal((ushort)0x1234, message.Tsig.OriginalId);
        Assert.True((await VerifyAsync(CreateHarness(vector), vector)).IsValid);
    }

    private static DnsMessage SoaQuery(ushort id) =>
        new()
        {
            Id = id,
            Questions =
            {
                new DnsQuestion(Example, DnsResourceRecordTypeEnum.Soa, DnsClassEnum.Internet),
            },
        };

    private static DnsResourceRecord ExampleSoa() =>
        new(
            Example,
            DnsResourceRecordTypeEnum.Soa,
            DnsClassEnum.Internet,
            3600,
            DnsRecordDataCodecRegistry.Encode(
                DnsResourceRecordTypeEnum.Soa,
                new SoaRecordData(
                    DnsName.Parse("ns.example.net."),
                    DnsName.Parse("hostmaster.example.org."),
                    1,
                    3600,
                    600,
                    86400,
                    300
                )
            )
        );

    private static DnsMessage SoaAnswer(ushort id)
    {
        DnsMessage answer = SoaQuery(id);
        answer.IsResponse = true;
        answer.IsAuthoritativeAnswer = true;
        answer.Answers.Add(ExampleSoa());

        return answer;
    }

    private static DnsMessage UpdateRequest(ushort id)
    {
        DnsMessage update = SoaQuery(id);
        update.Opcode = DnsOpcodeEnum.Update;
        update.AuthorityRecords.Add(
            new DnsResourceRecord(
                DnsName.Parse("www.example."),
                DnsResourceRecordTypeEnum.A,
                DnsClassEnum.Internet,
                300,
                DnsRecordDataCodecRegistry.Encode(
                    DnsResourceRecordTypeEnum.A,
                    new ARecordData(IPAddress.Parse("192.0.2.1"))
                )
            )
        );

        return update;
    }

    private static DnsMessage UpdateReply(ushort id)
    {
        DnsMessage reply = SoaQuery(id);
        reply.Opcode = DnsOpcodeEnum.Update;
        reply.IsResponse = true;

        return reply;
    }

    private static DnsMessage BuildUnsigned(string id) =>
        id switch
        {
            "V1" or "V2" => SoaQuery(0x1234),
            "V4" => SoaAnswer(0x1234),
            "V6" => UpdateRequest(0x3456),
            "V6-reply" => UpdateReply(0x3456),
            "A1" or "A2" or "A3" => SoaQuery(0x4567),
            "A1-reply" or "A2-reply" or "A3-reply" => SoaAnswer(0x4567),
            _ => throw new ArgumentOutOfRangeException(nameof(id)),
        };

    /// <summary>
    ///     Checks that signing reproduces the recorded wire format and signature bytes.
    /// </summary>
    [Theory]
    [InlineData("V1")]
    [InlineData("V2")]
    [InlineData("V4")]
    [InlineData("V6")]
    [InlineData("V6-reply")]
    [InlineData("A1")]
    [InlineData("A1-reply")]
    [InlineData("A2")]
    [InlineData("A2-reply")]
    [InlineData("A3")]
    [InlineData("A3-reply")]
    public async Task Sign_ReproducesTheVectorByteForByte(string id)
    {
        Vector vector = Vectors[id];
        Harness harness = CreateHarness(vector);
        DnsMessage message = BuildUnsigned(id);

        // Precondition: Ninlil serializes the same unsigned message as the other implementation.
        Assert.Equal(vector.UnsignedHex, Convert.ToHexStringLower(DnsMessageWriter.Write(message)));

        DnsMessage signed =
            vector.Kind == "request"
                ? await harness.Service.SignAsync(
                    message,
                    vector.KeyName.TrimEnd('.'),
                    vector.OriginalId
                )
                : await harness.Service.SignResponseAsync(
                    message,
                    vector.KeyName.TrimEnd('.'),
                    vector.OriginalId,
                    ChainMac(vector)
                );

        Assert.Equal(vector.WireHex, Convert.ToHexStringLower(DnsMessageWriter.Write(signed)));
    }

    /// <summary>Matches the recorded signed time-error response.</summary>
    [Fact]
    public async Task SignErrorResponse_ForBadTime_ReproducesV7()
    {
        Vector vector = Vectors["V7"];
        Vector request = Vectors["V1"];
        Harness harness = CreateHarness(request);

        // The server clock is 600 seconds ahead of the request; the reply repeats the request's
        // Time Signed and carries the server time in Other Data.
        harness.Clock.Set(At(request.TimeSigned + 600));

        DnsMessage requestMessage = DnsMessageReader.Read(request.Wire, out _);
        DnsMessage response = SoaQuery(0x1234);
        response.IsResponse = true;
        response.ResponseCode = DnsResponseCodeEnum.NotAuthoritative;
        Assert.Equal(
            vector.UnsignedHex,
            Convert.ToHexStringLower(DnsMessageWriter.Write(response))
        );

        TsigVerificationResult failure = TsigVerificationResult.Failure(
            DnsResponseCodeEnum.BadTime,
            harness.Keys[0]
        );
        DnsMessage signed = await harness.Service.SignErrorResponseAsync(
            response,
            requestMessage.Tsig,
            failure
        );

        Assert.Equal(vector.WireHex, Convert.ToHexStringLower(DnsMessageWriter.Write(signed)));
    }

    /// <summary>
    ///     This method replaces V1's TSIG record with one carrying a MAC of the given length and
    ///     returns the bytes as a transport would deliver them.
    /// </summary>
    private static (byte[] Wire, int Offset, DnsMessage Message) WithMacOfLength(
        Vector vector,
        int length
    )
    {
        DnsMessage message = DnsMessageReader.Read(vector.Wire, out _);
        DnsTsigOptions tsig = message.Tsig;
        message.Tsig = new DnsTsigOptions(
            tsig.KeyName,
            tsig.AlgorithmName,
            tsig.TimeSigned,
            tsig.Fudge,
            tsig.Mac.Concat(new byte[length]).Take(length).ToArray(),
            tsig.OriginalId,
            tsig.Error,
            tsig.OtherData
        );
        byte[] wire = DnsMessageWriter.Write(message);
        DnsMessage reparsed = DnsMessageReader.Read(wire, out int offset);

        return (wire, offset, reparsed);
    }

    /// <summary>
    ///     This test covers RFC 8945 §5.2.2.1 for every MAC size around the limits: above the hash
    ///     length and below the larger of 10 octets and half the hash length are FORMERR; a size in
    ///     between is a valid truncation, verified on its leading bytes (NoError here means
    ///     valid). RFC 8945 §5.2.4 lets local policy refuse a truncation the RFC allows with
    ///     BADTRUNC; Ninlil's policy floor is 12 octets (HMAC-SHA1-96), so HMAC-SHA1 with 10 or 11
    ///     octets is BADTRUNC. A truncated prefix of the real MAC stays valid because the digest
    ///     does not cover the TSIG record's MAC field.
    /// </summary>
    [Theory]
    [InlineData("V1", 33, DnsResponseCodeEnum.FormatError)]
    [InlineData("V1", 15, DnsResponseCodeEnum.FormatError)]
    [InlineData("V1", 0, DnsResponseCodeEnum.FormatError)]
    [InlineData("V1", 16, DnsResponseCodeEnum.NoError)]
    [InlineData("V1", 20, DnsResponseCodeEnum.NoError)]
    [InlineData("V1", 31, DnsResponseCodeEnum.NoError)]
    [InlineData("A1", 21, DnsResponseCodeEnum.FormatError)]
    [InlineData("A1", 9, DnsResponseCodeEnum.FormatError)]
    [InlineData("A1", 10, DnsResponseCodeEnum.BadTruncation)]
    [InlineData("A1", 11, DnsResponseCodeEnum.BadTruncation)]
    [InlineData("A1", 12, DnsResponseCodeEnum.NoError)]
    [InlineData("A1", 19, DnsResponseCodeEnum.NoError)]
    [InlineData("A2", 49, DnsResponseCodeEnum.FormatError)]
    [InlineData("A2", 23, DnsResponseCodeEnum.FormatError)]
    [InlineData("A2", 24, DnsResponseCodeEnum.NoError)]
    [InlineData("A3", 65, DnsResponseCodeEnum.FormatError)]
    [InlineData("A3", 31, DnsResponseCodeEnum.FormatError)]
    [InlineData("A3", 32, DnsResponseCodeEnum.NoError)]
    [InlineData("A3", 63, DnsResponseCodeEnum.NoError)]
    public async Task Verify_AMacOfAGivenSize_FollowsRfc8945Section5_2_2_1(
        string id,
        int length,
        DnsResponseCodeEnum expected
    )
    {
        Vector vector = Vectors[id];
        Harness harness = CreateHarness(vector);
        (byte[] wire, int offset, DnsMessage message) = WithMacOfLength(vector, length);

        TsigVerificationResult result = await harness.Service.VerifyAsync(wire, offset, message);

        Assert.Equal(expected, result.Error);
        Assert.Equal(expected == DnsResponseCodeEnum.NoError, result.IsValid);
    }

    /// <summary>Rejects a corrupted truncated MAC as BADSIG.</summary>
    [Fact]
    public async Task Verify_ATruncatedMacWithAWrongByte_IsBadSig()
    {
        Vector vector = Vectors["A1"];
        Harness harness = CreateHarness(vector);
        (byte[] wire, int offset, DnsMessage message) = WithMacOfLength(vector, 12);
        message.Tsig.Mac[0] ^= 0xFF;

        TsigVerificationResult result = await harness.Service.VerifyAsync(wire, offset, message);

        Assert.Equal(DnsResponseCodeEnum.BadVersionOrBadSignature, result.Error);
    }

    /// <summary>
    ///     Reports the time error before the truncation error for an authentic short MAC outside the
    ///     window.
    /// </summary>
    [Fact]
    public async Task Verify_AShortMacWithAWrongClock_IsBadTimeBeforeBadTrunc()
    {
        // RFC 8945 §5.2 checks the time (step 3) before the truncation policy (step 4).
        Vector vector = Vectors["A1"];
        Harness harness = CreateHarness(vector);
        harness.Clock.Advance(TimeSpan.FromHours(1));
        (byte[] wire, int offset, DnsMessage message) = WithMacOfLength(vector, 10);

        TsigVerificationResult result = await harness.Service.VerifyAsync(wire, offset, message);

        Assert.Equal(DnsResponseCodeEnum.BadTime, result.Error);
    }

    /// <summary>
    ///     Reports BADSIG before checking the length policy when a short MAC does not match.
    /// </summary>
    [Fact]
    public async Task Verify_AShortMacThatDoesNotMatch_IsBadSigBeforeBadTrunc()
    {
        // RFC 8945 §5.2 checks the MAC (step 2) before the truncation policy (step 4).
        Vector vector = Vectors["A1"];
        Harness harness = CreateHarness(vector);
        (byte[] wire, int offset, DnsMessage message) = WithMacOfLength(vector, 10);
        message.Tsig.Mac[0] ^= 0xFF;

        TsigVerificationResult result = await harness.Service.VerifyAsync(wire, offset, message);

        Assert.Equal(DnsResponseCodeEnum.BadVersionOrBadSignature, result.Error);
    }

    /// <summary>Checks that an error record without a MAC cannot pass authentication.</summary>
    [Fact]
    public async Task Verify_AnEmptyMacOnAnErrorRecord_IsNeverAccepted()
    {
        // RFC 8945 §5.2.2.1 allows a zero-length MAC on the unsigned TSIG error replies of
        // §5.3.2. It authenticates nothing, so it must not match an empty prefix.
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);
        (byte[] wire, int offset, DnsMessage message) = WithMacOfLength(vector, 0);
        DnsTsigOptions tsig = message.Tsig;
        message.Tsig = new DnsTsigOptions(
            tsig.KeyName,
            tsig.AlgorithmName,
            tsig.TimeSigned,
            tsig.Fudge,
            [],
            tsig.OriginalId,
            DnsResponseCodeEnum.BadKey,
            []
        );

        TsigVerificationResult result = await harness.Service.VerifyAsync(wire, offset, message);

        Assert.False(result.IsValid);
        Assert.Equal(DnsResponseCodeEnum.BadVersionOrBadSignature, result.Error);
    }

    /// <summary>
    ///     Checks that response signing uses the request MAC at the length received.
    /// </summary>
    [Fact]
    public async Task SignResponse_ForATruncatedRequest_DigestsTheTruncatedRequestMac()
    {
        // RFC 8945 §5.2.2.1: "The request MAC used when calculating the TSIG MAC for a reply is
        // the truncated request MAC." The digest starts with the MAC size (12), then the 12 octets.
        Vector request = Vectors["A1"];
        Harness harness = CreateHarness(request);
        (byte[] wire, int offset, DnsMessage message) = WithMacOfLength(request, 12);
        Assert.True((await harness.Service.VerifyAsync(wire, offset, message)).IsValid);
        byte[] truncatedRequestMac = message.Tsig.Mac;

        DnsMessage reply = await harness.Service.SignResponseAsync(
            SoaAnswer(0x4567),
            request.KeyName.TrimEnd('.'),
            request.OriginalId,
            truncatedRequestMac
        );

        DnsTsigOptions replyTsig = reply.Tsig;
        byte[] digestInput =
        [
            .. new byte[] { 0, 12 },
            .. truncatedRequestMac,
            .. Convert.FromHexString(Vectors["A1-reply"].UnsignedHex),
            .. TsigCodec.BuildVariables(replyTsig),
        ];
        byte[] expected = System.Security.Cryptography.HMACSHA1.HashData(
            request.Secret,
            digestInput
        );
        Assert.Equal(expected, replyTsig.Mac);
    }

    /// <summary>
    ///     Checks that authentication fails before reporting a clock error on a modified MAC.
    /// </summary>
    [Fact]
    public async Task Verify_ATamperedMacWithAWrongClock_IsBadSigNotBadTime()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);
        harness.Clock.Advance(TimeSpan.FromHours(1));
        byte[] wire = vector.Wire;

        // The MAC ends 6 octets before the end: Original ID, Error and Other Len follow it.
        wire[^7] ^= 0xFF;
        DnsMessage message = DnsMessageReader.Read(wire, out int offset);

        TsigVerificationResult result = await harness.Service.VerifyAsync(wire, offset, message);

        Assert.Equal(DnsResponseCodeEnum.BadVersionOrBadSignature, result.Error);
    }

    /// <summary>
    ///     Checks that an authentic stale request produces BADTIME and retains its signing key for the
    ///     reply.
    /// </summary>
    [Fact]
    public async Task Verify_AnIntactMessageWithAWrongClock_IsBadTimeAndCarriesTheKey()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);
        harness.Clock.Advance(TimeSpan.FromHours(1));

        TsigVerificationResult result = await VerifyAsync(harness, vector);

        Assert.Equal(DnsResponseCodeEnum.BadTime, result.Error);
        Assert.Same(harness.Keys[0], result.Key);
    }

    /// <summary>Accepts a timestamp near the inside of the permitted window.</summary>
    [Fact]
    public async Task Verify_ATimeJustInsideTheFudge_Succeeds()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);
        harness.Clock.Advance(TimeSpan.FromSeconds(vector.Fudge));

        Assert.True((await VerifyAsync(harness, vector)).IsValid);
    }

    /// <summary>Reports BADKEY when the stored key uses a different algorithm.</summary>
    [Fact]
    public async Task Verify_AKeyOfAnotherAlgorithm_IsBadKey()
    {
        Vector vector = Vectors["V1"];
        Harness harness = new(At(vector.TimeSigned));
        harness.AddKey("transfer-key", "hmac-sha512", new byte[64]);

        TsigVerificationResult result = await VerifyAsync(harness, vector);

        Assert.Equal(DnsResponseCodeEnum.BadKey, result.Error);
    }

    /// <summary>Rejects cluster-only keys for ordinary TSIG signing and verification.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task VerifyAndSign_WithAClusterKey_AreRefused(bool isInvite)
    {
        Vector vector = Vectors["V1"];
        Harness harness = new(At(vector.TimeSigned));
        harness.AddKey(
            "transfer-key",
            "hmac-sha256",
            vector.Secret,
            key =>
            {
                if (isInvite)
                    key.ClusterInviteExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1);
                else
                    key.ClusterNodeId = Guid.NewGuid();
            }
        );

        TsigVerificationResult result = await VerifyAsync(harness, vector);

        Assert.Equal(DnsResponseCodeEnum.BadKey, result.Error);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Service.SignAsync(SoaQuery(1), "transfer-key", 1)
        );
    }

    /// <summary>Checks that BADKEY and BADSIG replies use NOTAUTH and carry no MAC.</summary>
    [Fact]
    public async Task SignErrorResponse_ForBadKeyAndBadSig_IsAnUnsignedNotAuthReply()
    {
        Vector vector = Vectors["V2"];
        Harness harness = CreateHarness(vector);
        DnsMessage request = DnsMessageReader.Read(vector.Wire, out _);

        foreach (
            DnsResponseCodeEnum error in new[]
            {
                DnsResponseCodeEnum.BadKey,
                DnsResponseCodeEnum.BadVersionOrBadSignature,
                DnsResponseCodeEnum.BadTruncation,
            }
        )
        {
            DnsMessage response = SoaQuery(0x1234);
            response.IsResponse = true;

            DnsMessage result = await harness.Service.SignErrorResponseAsync(
                response,
                request.Tsig,
                TsigVerificationResult.Failure(error)
            );

            Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, result.ResponseCode);
            Assert.NotNull(result.Tsig);
            Assert.Empty(result.Tsig.Mac);
            Assert.Equal(error, result.Tsig.Error);
            Assert.Empty(result.Tsig.OtherData);
            Assert.Equal(request.Tsig.KeyName, result.Tsig.KeyName);
            Assert.Equal(request.Tsig.AlgorithmName, result.Tsig.AlgorithmName);
            Assert.Equal(request.Tsig.Fudge, result.Tsig.Fudge);
            Assert.Equal(response.Id, result.Tsig.OriginalId);
            Assert.Equal(
                (ulong)harness.Clock.GetUtcNow().ToUnixTimeSeconds(),
                result.Tsig.TimeSigned
            );

            // The extended code survives the wire; the header carries NOTAUTH.
            DnsMessage reparsed = DnsMessageReader.Read(DnsMessageWriter.Write(result), out _);
            Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, reparsed.ResponseCode);
            Assert.Equal(error, reparsed.Tsig.Error);
        }
    }

    /// <summary>Checks that a format error carries no TSIG record.</summary>
    [Fact]
    public async Task SignErrorResponse_ForFormErr_HasNoTsig()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);
        DnsMessage request = DnsMessageReader.Read(vector.Wire, out _);
        DnsMessage response = SoaQuery(0x1234);
        response.IsResponse = true;

        DnsMessage result = await harness.Service.SignErrorResponseAsync(
            response,
            request.Tsig,
            TsigVerificationResult.Failure(DnsResponseCodeEnum.FormatError)
        );

        Assert.Equal(DnsResponseCodeEnum.FormatError, result.ResponseCode);
        Assert.Null(result.Tsig);
    }

    /// <summary>
    ///     This method raises the signal a repository save raises for a TSIG key change.
    /// </summary>
    private static void NotifyKeysChanged(Harness harness) =>
        harness.CacheHost.Notifier.NotifyChanged([typeof(TsigKeyEntity)]);

    /// <summary>
    ///     This method verifies the vector again and again, advancing no clock, until the result is
    ///     the given error or the bounded wait ends. A refresh that follows only the age of the
    ///     copy runs in the background, so the result changes a moment after the clock moves.
    /// </summary>
    private static async Task<DnsResponseCodeEnum> VerifyUntilAsync(
        Harness harness,
        Vector vector,
        DnsResponseCodeEnum error
    )
    {
        TsigVerificationResult result = await VerifyAsync(harness, vector);

        for (int attempt = 0; attempt < 250 && result.Error != error; attempt++)
        {
            await Task.Delay(20);
            result = await VerifyAsync(harness, vector);
        }

        return result.Error;
    }

    /// <summary>Checks that a signaled key deletion prevents reuse on the next request.</summary>
    [Fact]
    public async Task KeyLookup_ADeletedKeyIsRefusedOnTheNextMessage()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);

        Assert.True((await VerifyAsync(harness, vector)).IsValid);

        harness.Keys.Clear();
        NotifyKeysChanged(harness);

        Assert.Equal(DnsResponseCodeEnum.BadKey, (await VerifyAsync(harness, vector)).Error);
    }

    /// <summary>Checks that a signaled disablement prevents reuse on the next request.</summary>
    [Fact]
    public async Task KeyLookup_ADisabledKeyIsRefusedOnTheNextMessage()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);

        Assert.True((await VerifyAsync(harness, vector)).IsValid);
        Assert.Equal(1, harness.Repository.LoadCount);

        // Replace the stored row by a disabled copy, as a database update would.
        TsigKeyEntity enabled = harness.Keys[0];
        harness.Keys[0] = new TsigKeyEntity
        {
            Id = enabled.Id,
            Name = enabled.Name,
            AlgorithmName = enabled.AlgorithmName,
            SecretEncrypted = enabled.SecretEncrypted,
            IsDisabled = true,
        };
        NotifyKeysChanged(harness);

        Assert.Equal(DnsResponseCodeEnum.BadKey, (await VerifyAsync(harness, vector)).Error);
        Assert.Equal(2, harness.Repository.LoadCount);
    }

    /// <summary>
    ///     Checks that cache expiry picks up a disabled key even without a change notification.
    /// </summary>
    [Fact]
    public async Task KeyLookup_WithoutAChangeSignal_ADisabledKeyIsRefusedAfterTheLifetime()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);

        Assert.True((await VerifyAsync(harness, vector)).IsValid);

        TsigKeyEntity enabled = harness.Keys[0];
        harness.Keys[0] = new TsigKeyEntity
        {
            Id = enabled.Id,
            Name = enabled.Name,
            AlgorithmName = enabled.AlgorithmName,
            SecretEncrypted = enabled.SecretEncrypted,
            IsDisabled = true,
        };

        // A change made by another node raises no signal here: the old copy is used until it is
        // older than the lifetime.
        Assert.True((await VerifyAsync(harness, vector)).IsValid);
        Assert.Equal(1, harness.Repository.LoadCount);

        harness.Clock.Advance(TsigKeyLookupCache.Lifetime + TimeSpan.FromSeconds(1));

        Assert.Equal(
            DnsResponseCodeEnum.BadKey,
            await VerifyUntilAsync(harness, vector, DnsResponseCodeEnum.BadKey)
        );
    }

    /// <summary>
    ///     Checks that an unknown name reuses an existing key snapshot without another load.
    /// </summary>
    [Fact]
    public async Task KeyLookup_AnUnknownNameIsAnsweredFromTheSameLoad()
    {
        Vector vector = Vectors["V1"];
        Harness harness = new(At(vector.TimeSigned));

        for (int i = 0; i < 3; i++)
            Assert.Equal(DnsResponseCodeEnum.BadKey, (await VerifyAsync(harness, vector)).Error);

        Assert.Equal(1, harness.Repository.LoadCount);
    }

    /// <summary>
    ///     Checks that mixed-case signing can find the lowercase row and also an exact mixed-case
    ///     match.
    /// </summary>
    [Fact]
    public async Task KeyLookup_AMixedCaseNameFindsTheLowercaseRowThenTheExactText()
    {
        Harness harness = new(DateTimeOffset.UtcNow);
        TsigKeyEntity legacy = harness.AddKey("Legacy.Key", "hmac-sha256", new byte[32]);
        TsigKeyEntity lower = harness.AddKey("lower.key", "hmac-sha256", new byte[32]);

        Assert.Same(legacy, await harness.CacheHost.Cache.FindAsync("Legacy.Key."));
        Assert.Same(lower, await harness.CacheHost.Cache.FindAsync("LOWER.key"));
        Assert.Null(await harness.CacheHost.Cache.FindAsync("LEGACY.key"));
        Assert.Equal(1, harness.Repository.LoadCount);
    }

    /// <summary>
    ///     Checks that an invalidated snapshot cannot serve keys after reload fails.
    /// </summary>
    [Fact]
    public async Task KeyLookup_AFailedReloadAfterAChange_RefusesEveryKeyUntilALoadSucceeds()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);

        Assert.True((await VerifyAsync(harness, vector)).IsValid);

        // The key is deleted, but the reload that follows the change fails: the old copy may
        // still hold the deleted key, so it must not be used.
        harness.Repository.FailLoads = true;
        NotifyKeysChanged(harness);

        Assert.Equal(DnsResponseCodeEnum.BadKey, (await VerifyAsync(harness, vector)).Error);

        harness.Repository.FailLoads = false;
        harness.Clock.Advance(TsigKeyLookupCache.Lifetime + TimeSpan.FromSeconds(1));

        // The key still exists in this test, so a successful load brings it back.
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            await VerifyUntilAsync(harness, vector, DnsResponseCodeEnum.NoError)
        );
    }

    /// <summary>
    ///     Checks that timeout during an invalidation reload leaves keys unavailable until a later
    ///     successful load.
    /// </summary>
    [Fact]
    public async Task KeyLookup_AReloadAfterAChangeThatTimesOut_RefusesEveryKeyUntilALoadSucceeds()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);

        Assert.True((await VerifyAsync(harness, vector)).IsValid);

        // The key is deleted and the reload that follows the change hangs. The refresh timeout is
        // a timer on the manual clock, so moving the clock past it ends the load.
        TsigKeyEntity key = harness.Keys[0];
        harness.Keys.Clear();
        harness.Repository.HangLoads = true;
        NotifyKeysChanged(harness);

        Task<TsigVerificationResult> waiting = VerifyAsync(harness, vector);
        await harness.Repository.HangStarted.Task;
        harness.Clock.Advance(TimeSpan.FromSeconds(31));

        Assert.Equal(DnsResponseCodeEnum.BadKey, (await waiting).Error);

        // The failure is not served as a good copy: the next message is refused as well.
        Assert.Equal(DnsResponseCodeEnum.BadKey, (await VerifyAsync(harness, vector)).Error);

        // A later successful load serves the current keys again.
        harness.Repository.HangLoads = false;
        harness.Keys.Add(key);
        NotifyKeysChanged(harness);

        Assert.Equal(DnsResponseCodeEnum.NoError, (await VerifyAsync(harness, vector)).Error);
    }

    /// <summary>
    ///     Checks that timeout on an age-based refresh retains the last loaded keys.
    /// </summary>
    [Fact]
    public async Task KeyLookup_ARefreshOnlyForAgeThatTimesOut_KeepsTheLastGoodKeys()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);

        Assert.True((await VerifyAsync(harness, vector)).IsValid);

        harness.Repository.HangLoads = true;
        harness.Clock.Advance(TsigKeyLookupCache.Lifetime + TimeSpan.FromSeconds(1));

        // The read that starts the refresh still sees the old copy while the load hangs.
        Assert.True((await VerifyAsync(harness, vector)).IsValid);
        await harness.Repository.HangStarted.Task;
        harness.Clock.Advance(TimeSpan.FromSeconds(31));

        Assert.True((await VerifyAsync(harness, vector)).IsValid);
    }

    /// <summary>
    ///     Checks that failure of an age-based refresh retains the last loaded keys.
    /// </summary>
    [Fact]
    public async Task KeyLookup_AFailedRefreshOnlyForAge_KeepsTheLastGoodKeys()
    {
        Vector vector = Vectors["V1"];
        Harness harness = CreateHarness(vector);

        Assert.True((await VerifyAsync(harness, vector)).IsValid);

        harness.Repository.FailLoads = true;
        harness.Clock.Advance(TsigKeyLookupCache.Lifetime + TimeSpan.FromSeconds(1));

        // The read that starts the failing refresh and every later one still see the old copy.
        for (int i = 0; i < 3; i++)
        {
            Assert.True((await VerifyAsync(harness, vector)).IsValid);
            await Task.Delay(20);
        }
    }
}
