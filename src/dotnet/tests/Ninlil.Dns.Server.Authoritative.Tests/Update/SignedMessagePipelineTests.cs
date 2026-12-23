using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Extension;
using Ninlil.Dns.Server.Authoritative.CloudSync;
using Ninlil.Dns.Server.Authoritative.Extension;
using Ninlil.Dns.Server.Core.Extension;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Dnssec.Extension;
using Ninlil.Dns.Server.Tsig;
using Ninlil.Dns.Server.Tsig.Extension;
using Ninlil.Dns.Server.Tsig.Gss;
using Xunit;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Tests.Update;

/// <summary>
///     This class tests TSIG-signed QUERY, NOTIFY and UPDATE messages through the real
///     <see cref="DnsQueryProcessingPipeline" />, the real TSIG service and the real authoritative
///     resolvers on one host with a temporary SQLite database. A request is signed with
///     <see cref="ITsigService.SignAsync" />, sent as raw bytes and the reply is verified with
///     <see cref="ITsigService.VerifyResponseAsync" /> against the request MAC. No socket is
///     involved.
/// </summary>
public sealed class SignedMessagePipelineTests : IAsyncLifetime
{
    private const string ZoneName = "signed-update.example.com";

    // Updates are enabled, but no key is listed, so no key may update it.
    private const string UnboundZoneName = "unbound-update.example.com";

    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-dns-signed-pipeline-tests-{Guid.NewGuid()}.sqlite3"
    );

    // A CloudPrimary zone with an SOA, updates enabled and the test key bound.
    private const string CloudZoneName = "signed-cloud-update.example.com";

    private readonly OffsetTimeProvider _clock = new();
    private readonly RecordingCloudSyncTrigger _trigger = new();
    private Guid _cloudZoneId;

    private IHost _host;
    private Guid _zoneId;
    private string _keyName;
    private string _unlistedKeyName;

    /// <summary>
    ///     This clock reads the system time plus a settable offset, so a test can sign a request
    ///     "in the past". Timers still use the system clock, so the host's background services are
    ///     unaffected.
    /// </summary>
    private sealed class OffsetTimeProvider : TimeProvider
    {
        /// <summary>
        ///     Moves the fixture's clock relative to the ordinary timestamp for time validation
        ///     cases.
        /// </summary>
        public TimeSpan Offset { get; set; }

        /// <summary>Returns the offset clock reading used by signature time validation.</summary>
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
    }

    /// <summary>
    ///     This fake replaces the registered <see cref="ICloudZoneSyncTrigger" /> and records the
    ///     zones a push was requested for, so no provider is involved.
    /// </summary>
    private sealed class RecordingCloudSyncTrigger : ICloudZoneSyncTrigger
    {
        /// <summary>This property lists the zone ids passed to <see cref="RequestSync" />.</summary>
        public List<Guid> Requested { get; } = [];

        /// <inheritdoc />
        public Task SyncZoneNowAsync(Guid zoneId, CancellationToken stoppingToken) =>
            Task.CompletedTask;

        /// <inheritdoc />
        public void RequestSync(Guid zoneId)
        {
            lock (Requested)
                Requested.Add(zoneId);
        }
    }

    /// <summary>
    ///     Builds the fixture pipeline with seeded zone data and configured authentication
    ///     services.
    /// </summary>
    public async Task InitializeAsync()
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration["Storage:ConnectionString"] = $"Data Source={_databasePath}";
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddNinlilDnsEntityFrameworkCore(builder.Configuration);
        builder.Services.AddNinlilDnsServerCore(builder.Configuration);
        builder.Services.AddSingleton<IDataProtectionProvider>(
            new EphemeralDataProtectionProvider()
        );
        builder.Configuration["DnsServer:Tsig:Gss:Enable"] = "true";
        builder.Services.AddSingleton<IGssSecurityContextFactory, FakeAcceptorFactory>();
        builder.Services.AddNinlilDnsServerTsig(builder.Configuration);
        builder.Services.AddNinlilDnsServerDnssec();
        builder.Services.AddNinlilDnsServerAuthoritative(builder.Configuration);

        // The last registration wins, so the resolver gets the recording fake.
        builder.Services.AddSingleton<ICloudZoneSyncTrigger>(_trigger);

        _host = builder.Build();

        await using AsyncServiceScope seedScope = _host.Services.CreateAsyncScope();
        NinlilDnsContext context = seedScope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        await context.Database.EnsureCreatedAsync();

        IZoneRepository zoneRepository =
            seedScope.ServiceProvider.GetRequiredService<IZoneRepository>();
        IRecordRepository recordRepository =
            seedScope.ServiceProvider.GetRequiredService<IRecordRepository>();
        IUnitOfWork unitOfWork = seedScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        ITsigKeyRepository tsigKeyRepository =
            seedScope.ServiceProvider.GetRequiredService<ITsigKeyRepository>();
        IDataProtectionProvider dataProtectionProvider =
            seedScope.ServiceProvider.GetRequiredService<IDataProtectionProvider>();

        _zoneId = Guid.NewGuid();
        _keyName = $"pipeline-test-key-{Guid.NewGuid()}";
        await zoneRepository.AddAsync(
            new ZoneEntity
            {
                Id = _zoneId,
                Name = ZoneName,
                Type = ZoneTypeEnum.Primary,
                DynamicUpdateEnabled = true,
                UpdateTsigKeyNames = [_keyName.ToUpperInvariant()],
                GssUpdateEnabled = true,
                GssUpdatePrincipals = ["*@EXAMPLE.TEST"],
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        await zoneRepository.AddAsync(
            new ZoneEntity
            {
                Id = Guid.NewGuid(),
                Name = UnboundZoneName,
                Type = ZoneTypeEnum.Primary,
                DynamicUpdateEnabled = true,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        _cloudZoneId = Guid.NewGuid();
        await zoneRepository.AddAsync(
            new ZoneEntity
            {
                Id = _cloudZoneId,
                Name = CloudZoneName,
                Type = ZoneTypeEnum.CloudPrimary,
                DynamicUpdateEnabled = true,
                UpdateTsigKeyNames = [_keyName],
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        await unitOfWork.SaveChangesAsync();

        await recordRepository.AddAsync(
            new RecordEntity
            {
                Id = Guid.NewGuid(),
                ZoneId = _cloudZoneId,
                Name = CloudZoneName,
                Type = DnsResourceRecordTypeEnum.Soa,
                Class = DnsClassEnum.Internet,
                TimeToLiveSeconds = 3600,
                DataJson = Ninlil.Common.Serializer.JsonSerializer.Serialize(
                    typeof(SoaRecordData),
                    new SoaRecordData(
                        DnsName.Parse($"ns1.{CloudZoneName}"),
                        DnsName.Parse($"admin.{CloudZoneName}"),
                        100,
                        3600,
                        900,
                        604800,
                        3600
                    )
                ),
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        await recordRepository.AddAsync(
            new RecordEntity
            {
                Id = Guid.NewGuid(),
                ZoneId = _zoneId,
                Name = ZoneName,
                Type = DnsResourceRecordTypeEnum.Soa,
                Class = DnsClassEnum.Internet,
                TimeToLiveSeconds = 3600,
                DataJson = Ninlil.Common.Serializer.JsonSerializer.Serialize(
                    typeof(SoaRecordData),
                    new SoaRecordData(
                        DnsName.Parse($"ns1.{ZoneName}"),
                        DnsName.Parse($"admin.{ZoneName}"),
                        100,
                        3600,
                        900,
                        604800,
                        3600
                    )
                ),
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );

        IDataProtector protector = dataProtectionProvider.CreateProtector(
            "Ninlil.Dns.Server.Tsig.SharedSecret"
        );
        byte[] rawSecret = new byte[32];
        Random.Shared.NextBytes(rawSecret);

        _unlistedKeyName = $"pipeline-unlisted-key-{Guid.NewGuid()}";

        foreach (string name in new[] { _keyName, _unlistedKeyName })
            await tsigKeyRepository.AddAsync(
                new TsigKeyEntity
                {
                    Id = Guid.NewGuid(),
                    Name = name,
                    AlgorithmName = "hmac-sha256",
                    SecretEncrypted = protector.Protect(Convert.ToBase64String(rawSecret)),
                    IsDisabled = false,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );
        await unitOfWork.SaveChangesAsync();

        // Starts the zone cache and the pipeline's workers (the pipeline is a hosted service).
        await _host.StartAsync();
    }

    /// <summary>
    ///     Stops the pipeline host and removes the database after exercising signed messages.
    /// </summary>
    public async Task DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();

        TemporaryFiles.DeleteSqliteDatabase(_databasePath);
    }

    private static DnsQuestion SoaQuestion(string name) =>
        new(DnsName.Parse(name), DnsResourceRecordTypeEnum.Soa, DnsClassEnum.Internet);

    /// <summary>
    ///     This method sends raw request bytes over a simulated UDP transport and returns the
    ///     reply bytes.
    /// </summary>
    private async Task<byte[]> SendAsync(byte[] requestBytes)
    {
        DnsQueryProcessingPipeline pipeline =
            _host.Services.GetRequiredService<DnsQueryProcessingPipeline>();
        TaskCompletionSource<byte[]> reply = new();

        await pipeline.EnqueueAsync(
            new DnsInboundMessage(
                requestBytes,
                DnsTransportProtocolEnum.Udp,
                IPAddress.Loopback,
                (bytes, _) =>
                {
                    reply.TrySetResult(bytes.ToArray());
                    return ValueTask.CompletedTask;
                }
            )
        );

        return await reply.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private async Task<DnsMessage> SignAsync(DnsMessage request, string keyName = null)
    {
        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        ITsigService tsigService = scope.ServiceProvider.GetRequiredService<ITsigService>();

        return await tsigService.SignAsync(request, keyName ?? _keyName, request.Id);
    }

    /// <summary>
    ///     This method checks that the reply's TSIG record verifies as an answer to the request.
    /// </summary>
    private async Task AssertSignedReplyAsync(DnsMessage signedRequest, byte[] replyBytes)
    {
        DnsMessage reply = DnsMessageReader.Read(replyBytes, out int tsigOffset);
        Assert.NotNull(reply.Tsig);

        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        ITsigService tsigService = scope.ServiceProvider.GetRequiredService<ITsigService>();
        TsigVerificationResult result = await tsigService.VerifyResponseAsync(
            replyBytes,
            tsigOffset,
            reply,
            signedRequest.Tsig.Mac,
            reply.Tsig.KeyName.ToString()
        );

        Assert.True(result.IsValid, $"The reply's TSIG failed with {result.Error}.");
    }

    private static DnsMessage BuildUpdate(
        string hostName,
        byte lastOctet,
        string zoneName = ZoneName
    ) =>
        new()
        {
            Id = 501,
            Opcode = DnsOpcodeEnum.Update,
            Questions = { SoaQuestion(zoneName) },
            AuthorityRecords =
            {
                new DnsResourceRecord(
                    DnsName.Parse(hostName),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet,
                    300,
                    [192, 0, 2, lastOctet]
                ),
            },
        };

    /// <summary>Negotiates two independent keys through the wire pipeline and checks their signed results.</summary>
    [Fact]
    public async Task UpdateAuthorization_NegotiatesTwoPrincipals_OnlyTheClaimantCanUpdate()
    {
        string name = $"claimed.{ZoneName}";
        DnsName algorithm = DnsName.Parse("gss-tsig");
        foreach (byte peer in new byte[] { 1, 2, 1 })
        {
            DnsName key = DnsName.Parse($"session-{Guid.NewGuid():N}.example");
            DnsMessage negotiation = new()
            {
                Id = 33,
                Questions = [new(key, DnsResourceRecordTypeEnum.TKey, DnsClassEnum.Any)],
                AdditionalRecords =
                [
                    new(
                        key,
                        DnsResourceRecordTypeEnum.TKey,
                        DnsClassEnum.Any,
                        0,
                        new TkeyRecordDataCodec().Write(
                            new TkeyRecordData(
                                algorithm,
                                0,
                                0,
                                TkeyModeEnum.GssApiNegotiation,
                                DnsResponseCodeEnum.NoError,
                                [peer],
                                []
                            )
                        )
                    ),
                ],
            };
            DnsMessage accepted = DnsMessageReader.Read(
                await SendAsync(DnsMessageWriter.Write(negotiation))
            );
            Assert.Equal(key, accepted.Tsig.KeyName);

            DnsMessage request = BuildUpdate(name, peer);
            DnsTsigOptions unsigned = new(
                key,
                algorithm,
                (ulong)_clock.GetUtcNow().ToUnixTimeSeconds(),
                300,
                [],
                request.Id,
                DnsResponseCodeEnum.NoError,
                []
            );
            byte[] input = TsigCodec.BuildDigestInput(
                TsigDigestKindEnum.Request,
                DnsMessageWriter.Write(request),
                unsigned,
                null,
                null
            );
            byte[] mac = HMACSHA256.HashData(new byte[] { peer }, input);
            request.Tsig = new(
                key,
                algorithm,
                unsigned.TimeSigned,
                300,
                mac,
                request.Id,
                DnsResponseCodeEnum.NoError,
                []
            );
            DnsMessage reply = DnsMessageReader.Read(
                await SendAsync(DnsMessageWriter.Write(request))
            );
            Assert.Equal(
                peer == 1 ? DnsResponseCodeEnum.NoError : DnsResponseCodeEnum.Refused,
                reply.ResponseCode
            );
            DnsTsigOptions signature = reply.Tsig;
            reply.Tsig = null;
            byte[] digest = TsigCodec.BuildDigestInput(
                TsigDigestKindEnum.FirstResponse,
                DnsMessageWriter.Write(reply),
                signature,
                mac,
                null
            );
            Assert.Equal(HMACSHA256.HashData(new byte[] { peer }, digest), signature.Mac);
        }

        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        IDnsNameOwnerRepository owners =
            scope.ServiceProvider.GetRequiredService<IDnsNameOwnerRepository>();
        Assert.Equal("peer1@EXAMPLE.TEST", (await owners.GetAsync(_zoneId, name)).Principal);
        Assert.Single(
            await scope
                .ServiceProvider.GetRequiredService<IRecordRepository>()
                .FindByNameAsync(_zoneId, name, DnsResourceRecordTypeEnum.A)
        );
    }

    /// <summary>Creates a fresh deterministic acceptor for each key exchange in the test host.</summary>
    private sealed class FakeAcceptorFactory : IGssSecurityContextFactory
    {
        /// <summary>
        ///     Makes each fixture handshake begin with its own accepting security context.
        /// </summary>
        public IGssSecurityContext Create() => new FakeAcceptor();
    }

    /// <summary>Uses the single-byte input to identify a peer and sign test messages without a KDC.</summary>
    private sealed class FakeAcceptor : IGssSecurityContext
    {
        private byte peer;

        /// <summary>
        ///     Reports whether the fake security context has an established peer identity.
        /// </summary>
        public bool IsComplete => peer != 0;

        /// <summary>Exposes the fixture principal associated with the selected peer.</summary>
        public string RemotePrincipal => $"peer{peer}@EXAMPLE.TEST";

        /// <summary>
        ///     Gives the established fixture context a future expiration so ordinary exchanges can
        ///     complete.
        /// </summary>
        public DateTimeOffset? ExpiresAtUtc => DateTimeOffset.UtcNow.AddMinutes(10);

        /// <summary>Completes the fake acceptance exchange and selects its peer.</summary>
        public bool Step(byte[] token, out byte[] outToken)
        {
            peer = token.Single();
            outToken = [peer];
            return true;
        }

        /// <summary>
        ///     Supplies the deterministic message integrity value for the fixture peer.
        /// </summary>
        public byte[] GetMic(ReadOnlySpan<byte> message) =>
            HMACSHA256.HashData(new byte[] { peer }, message);

        /// <summary>
        ///     Validates message integrity against the same established test context.
        /// </summary>
        public bool VerifyMic(ReadOnlySpan<byte> message, ReadOnlySpan<byte> mic) =>
            GetMic(message).AsSpan().SequenceEqual(mic);

        /// <summary>
        ///     Requires no native resource cleanup because the security context is a fake.
        /// </summary>
        public void Dispose() { }
    }

    /// <summary>
    ///     Verifies the signed SOA reply against the corresponding authenticated request.
    /// </summary>
    [Fact]
    public async Task SignedSoaQuery_GetsAnAnswerWhoseTsigVerifiesAgainstTheRequestMac()
    {
        DnsMessage signed = await SignAsync(
            new DnsMessage
            {
                Id = 500,
                Opcode = DnsOpcodeEnum.Query,
                Questions = { SoaQuestion(ZoneName) },
            }
        );

        byte[] replyBytes = await SendAsync(DnsMessageWriter.Write(signed));

        DnsMessage reply = DnsMessageReader.Read(replyBytes);
        Assert.Equal(DnsResponseCodeEnum.NoError, reply.ResponseCode);
        Assert.Contains(reply.Answers, record => record.Type == DnsResourceRecordTypeEnum.Soa);
        await AssertSignedReplyAsync(signed, replyBytes);
    }

    /// <summary>
    ///     Returns a signed refusal when the zone named in a notification is not hosted.
    /// </summary>
    [Fact]
    public async Task SignedNotifyForAZoneThisServerDoesNotHold_GetsASignedRefusedReply()
    {
        DnsMessage signed = await SignAsync(
            new DnsMessage
            {
                Id = 502,
                Opcode = DnsOpcodeEnum.Notify,
                Questions = { SoaQuestion("not-held.example.net") },
            }
        );

        byte[] replyBytes = await SendAsync(DnsMessageWriter.Write(signed));

        Assert.Equal(DnsResponseCodeEnum.Refused, DnsMessageReader.Read(replyBytes).ResponseCode);
        await AssertSignedReplyAsync(signed, replyBytes);
    }

    /// <summary>
    ///     Persists the authorized mutation and verifies the signed successful response.
    /// </summary>
    [Fact]
    public async Task SignedUpdateWithAValidKey_AppliesTheChangeAndGetsASignedNoErrorReply()
    {
        DnsMessage signed = await SignAsync(BuildUpdate($"added.{ZoneName}", 55));

        byte[] replyBytes = await SendAsync(DnsMessageWriter.Write(signed));

        Assert.Equal(DnsResponseCodeEnum.NoError, DnsMessageReader.Read(replyBytes).ResponseCode);
        await AssertSignedReplyAsync(signed, replyBytes);

        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        IReadOnlyList<RecordEntity> records = await scope
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .ListByZoneIdAsync(_zoneId);
        Assert.Contains(
            records,
            record =>
                record.Type == DnsResourceRecordTypeEnum.A
                && record.Name.StartsWith("added.", StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>
    ///     Refuses an update when its body fails integrity validation and checks the authentication
    ///     error response.
    /// </summary>
    [Fact]
    public async Task SignedUpdateWithATamperedBody_GetsNotAuthWithBadSigAndAnEmptyMac()
    {
        DnsMessage signed = await SignAsync(BuildUpdate($"tampered.{ZoneName}", 56));

        // Adding a record after signing makes the MAC wrong, the same as a wrong secret would.
        signed.AuthorityRecords.Add(
            new DnsResourceRecord(
                DnsName.Parse($"extra.{ZoneName}"),
                DnsResourceRecordTypeEnum.A,
                DnsClassEnum.Internet,
                300,
                [192, 0, 2, 99]
            )
        );

        byte[] replyBytes = await SendAsync(DnsMessageWriter.Write(signed));
        DnsMessage reply = DnsMessageReader.Read(replyBytes);

        // BADSIG (16) does not fit the four-bit header field, so the header says NOTAUTH.
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, reply.ResponseCode);
        Assert.NotNull(reply.Tsig);
        Assert.Equal(DnsResponseCodeEnum.BadVersionOrBadSignature, reply.Tsig.Error);
        Assert.Empty(reply.Tsig.Mac);

        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        IReadOnlyList<RecordEntity> records = await scope
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .ListByZoneIdAsync(_zoneId);
        Assert.DoesNotContain(
            records,
            record => record.Name.StartsWith("tampered.", StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>
    ///     Rejects a message signed under an unknown key name and omits a reply MAC.
    /// </summary>
    [Fact]
    public async Task SignedUpdateWithAnUnknownKey_GetsNotAuthWithBadKey()
    {
        DnsMessage signed = await SignAsync(BuildUpdate($"unknown-key.{ZoneName}", 57));
        DnsTsigOptions original = signed.Tsig;
        signed.Tsig = new DnsTsigOptions(
            DnsName.Parse("no-such-key.example."),
            original.AlgorithmName,
            original.TimeSigned,
            original.Fudge,
            original.Mac,
            original.OriginalId,
            original.Error,
            original.OtherData
        );

        DnsMessage reply = DnsMessageReader.Read(await SendAsync(DnsMessageWriter.Write(signed)));

        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, reply.ResponseCode);
        Assert.Equal(DnsResponseCodeEnum.BadKey, reply.Tsig.Error);
        Assert.Empty(reply.Tsig.Mac);
    }

    /// <summary>Checks that the stale-time error reply is itself authenticated.</summary>
    [Fact]
    public async Task SignedUpdateWithAStaleTime_GetsASignedBadTimeReply()
    {
        // Sign ten minutes in the past (the default fudge is five minutes), then send "now".
        _clock.Offset = TimeSpan.FromMinutes(-10);
        DnsMessage signed;

        try
        {
            signed = await SignAsync(BuildUpdate($"stale.{ZoneName}", 58));
        }
        finally
        {
            _clock.Offset = TimeSpan.Zero;
        }

        byte[] replyBytes = await SendAsync(DnsMessageWriter.Write(signed));
        DnsMessage reply = DnsMessageReader.Read(replyBytes);

        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, reply.ResponseCode);
        Assert.Equal(DnsResponseCodeEnum.BadTime, reply.Tsig.Error);
        // RFC 8945 §5.2.3: the reply is signed, repeats the request's Time Signed and carries
        // the server time (six octets) in Other Data.
        Assert.NotEmpty(reply.Tsig.Mac);
        Assert.Equal(signed.Tsig.TimeSigned, reply.Tsig.TimeSigned);
        Assert.Equal(6, reply.Tsig.OtherData.Length);
    }

    /// <summary>Rejects unsigned update traffic and leaves the reply unsigned.</summary>
    [Fact]
    public async Task UnsignedUpdate_IsRefusedWithoutATsigRecord()
    {
        byte[] replyBytes = await SendAsync(
            DnsMessageWriter.Write(BuildUpdate($"unsigned.{ZoneName}", 59))
        );
        DnsMessage reply = DnsMessageReader.Read(replyBytes);

        Assert.Equal(DnsResponseCodeEnum.Refused, reply.ResponseCode);
        Assert.Null(reply.Tsig);
    }

    /// <summary>
    ///     Uses the zone's own key binding to refuse an otherwise valid signed update without
    ///     adding the proposed record.
    /// </summary>
    [Fact]
    public async Task SignedUpdateWithAValidKeyNotListedForTheZone_GetsASignedRefusedAndChangesNothing()
    {
        DnsMessage signed = await SignAsync(
            BuildUpdate($"unlisted.{ZoneName}", 60),
            _unlistedKeyName
        );

        byte[] replyBytes = await SendAsync(DnsMessageWriter.Write(signed));

        Assert.Equal(DnsResponseCodeEnum.Refused, DnsMessageReader.Read(replyBytes).ResponseCode);
        await AssertSignedReplyAsync(signed, replyBytes);

        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        IReadOnlyList<RecordEntity> records = await scope
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .ListByZoneIdAsync(_zoneId);
        Assert.DoesNotContain(
            records,
            record => record.Name.StartsWith("unlisted.", StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>
    ///     Treats an empty key binding as granting access to none of the configured keys.
    /// </summary>
    [Fact]
    public async Task SignedUpdateForAZoneWithAnEmptyKeyList_GetsASignedRefusedForEveryKey()
    {
        foreach (string key in new[] { _keyName, _unlistedKeyName })
        {
            DnsMessage signed = await SignAsync(
                BuildUpdate($"x.{UnboundZoneName}", 61, UnboundZoneName),
                key
            );

            byte[] replyBytes = await SendAsync(DnsMessageWriter.Write(signed));

            Assert.Equal(
                DnsResponseCodeEnum.Refused,
                DnsMessageReader.Read(replyBytes).ResponseCode
            );
            await AssertSignedReplyAsync(signed, replyBytes);
        }
    }

    /// <summary>
    ///     Stores the authorized cloud-primary change, advances its serial and requests exactly one
    ///     push.
    /// </summary>
    [Fact]
    public async Task SignedUpdateToACloudPrimaryZone_IsAppliedBumpsTheSerialAndRequestsOnePush()
    {
        DnsMessage signed = await SignAsync(
            BuildUpdate($"cloud.{CloudZoneName}", 70, CloudZoneName)
        );

        byte[] replyBytes = await SendAsync(DnsMessageWriter.Write(signed));

        Assert.Equal(DnsResponseCodeEnum.NoError, DnsMessageReader.Read(replyBytes).ResponseCode);
        await AssertSignedReplyAsync(signed, replyBytes);

        await using AsyncServiceScope scope = _host.Services.CreateAsyncScope();
        IReadOnlyList<RecordEntity> records = await scope
            .ServiceProvider.GetRequiredService<IRecordRepository>()
            .ListByZoneIdAsync(_cloudZoneId);
        Assert.Contains(
            records,
            record =>
                record.Type == DnsResourceRecordTypeEnum.A
                && record.Name.StartsWith("cloud.", StringComparison.OrdinalIgnoreCase)
        );
        RecordEntity soa = records.Single(record => record.Type == DnsResourceRecordTypeEnum.Soa);
        Assert.Equal(
            101u,
            Ninlil.Common.Serializer.JsonSerializer.Deserialize<SoaRecordData>(soa.DataJson).Serial
        );
        Assert.Equal([_cloudZoneId], _trigger.Requested);
    }

    /// <summary>
    ///     Returns an authenticated refusal for an unbound key without scheduling a cloud push.
    /// </summary>
    [Fact]
    public async Task SignedUpdateToACloudPrimaryZoneWithAnUnlistedKey_GetsASignedRefusedAndRequestsNoPush()
    {
        DnsMessage signed = await SignAsync(
            BuildUpdate($"cloud-unlisted.{CloudZoneName}", 71, CloudZoneName),
            _unlistedKeyName
        );

        byte[] replyBytes = await SendAsync(DnsMessageWriter.Write(signed));

        Assert.Equal(DnsResponseCodeEnum.Refused, DnsMessageReader.Read(replyBytes).ResponseCode);
        await AssertSignedReplyAsync(signed, replyBytes);
        Assert.Empty(_trigger.Requested);
    }
}
