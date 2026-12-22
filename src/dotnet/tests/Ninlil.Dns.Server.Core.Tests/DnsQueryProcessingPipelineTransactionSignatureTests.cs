using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Cookies;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Core.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests;

/// <summary>
///     This class tests how <see cref="DnsQueryProcessingPipeline" /> uses an
///     <see cref="IDnsTransactionSignatureService" />: verifying a signed request, skipping the
///     resolvers when verification fails, and signing the reply as the last step, after the cookie
///     option and the UDP truncation. The service is a fake, so no key store is involved; the
///     pipeline runs without a socket and the tests capture the reply bytes.
/// </summary>
public sealed class DnsQueryProcessingPipelineTransactionSignatureTests
{
    private static readonly IPAddress RemoteAddress = IPAddress.Parse("203.0.113.78");

    private static readonly byte[] RequestMac = [1, 2, 3, 4];

    /// <summary>
    ///     This fake verifies to a fixed outcome and "signs" by attaching a TSIG record with a
    ///     marker MAC to a copy. It records what <c>SignAsync</c> was given.
    /// </summary>
    private sealed class FakeSignatureService(
        bool verified,
        DnsResponseCodeEnum error = DnsResponseCodeEnum.NoError,
        int signatureLength = 0
    ) : IDnsTransactionSignatureService
    {
        /// <summary>
        ///     Counts verification calls caused by incoming signed requests.
        /// </summary>
        public int VerifyCount { get; private set; }

        /// <summary>
        ///     Counts invocations of the response-signing hook.
        /// </summary>
        public int SignCount { get; private set; }

        /// <summary>
        ///     Captures the DNS message at the signing boundary for assertions about error codes.
        /// </summary>
        public DnsMessage SignedInput { get; private set; }

        /// <summary>
        ///     Shows whether the response was already truncated when signing began.
        /// </summary>
        public bool InputWasTruncated { get; private set; }

        /// <summary>
        ///     Shows whether cookie negotiation had attached its option before signing.
        /// </summary>
        public bool InputHadCookie { get; private set; }

        /// <summary>
        ///     Records that verification ran and supplies the fixture's authentication result.
        /// </summary>
        public ValueTask<DnsTransactionSignature> VerifyAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            VerifyCount++;
            return ValueTask.FromResult(
                new DnsTransactionSignature(
                    context.Request.Tsig.KeyName.ToString(),
                    verified,
                    error,
                    context.Request.Tsig
                )
            );
        }

        /// <summary>
        ///     Captures the final unsigned response shape before adding the fixture TSIG record.
        /// </summary>
        public ValueTask<DnsMessage> SignAsync(
            DnsMessage response,
            DnsTransactionSignature signature,
            CancellationToken stoppingToken = default
        )
        {
            SignCount++;
            SignedInput = response;
            InputWasTruncated = response.IsTruncated;
            InputHadCookie =
                response.Edns?.Options.Any(option =>
                    option.Code == (ushort)EdnsOptionCodeEnum.Cookie
                ) == true;

            DnsMessage copy = new()
            {
                Id = response.Id,
                IsResponse = true,
                Opcode = response.Opcode,
                IsTruncated = response.IsTruncated,
                ResponseCode = response.ResponseCode,
                Questions = [.. response.Questions],
                Answers = [.. response.Answers],
                Edns = response.Edns,
                Tsig = new DnsTsigOptions(
                    signature.RequestTsig.KeyName,
                    signature.RequestTsig.AlgorithmName,
                    1,
                    300,
                    new byte[] { 9, 9, 9 },
                    response.Id,
                    DnsResponseCodeEnum.NoError,
                    []
                ),
            };

            return ValueTask.FromResult(copy);
        }

        /// <summary>
        ///     Supplies the wire-size allowance the pipeline should reserve for the signature.
        /// </summary>
        public int GetSignatureLength(DnsTransactionSignature signature) => signatureLength;
    }

    /// <summary>
    ///     Counts resolver calls and exposes the transaction signature visible during resolution.
    /// </summary>
    private sealed class CountingResolver(int answerCount) : IDnsQueryResolver
    {
        /// <summary>
        ///     Shows whether the request passed signature verification and reached dispatch.
        /// </summary>
        public int CallCount { get; private set; }

        /// <summary>
        ///     Stores the signature metadata received through the query context.
        /// </summary>
        public DnsTransactionSignature SeenSignature { get; private set; }

        /// <summary>
        ///     Builds a synthetic response with the configured number of addresses and records the
        ///     context signature.
        /// </summary>
        public ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            CallCount++;
            SeenSignature = context.TransactionSignature;

            DnsMessage response = new()
            {
                Id = context.Request.Id,
                IsResponse = true,
                Opcode = context.Request.Opcode,
                Questions = [.. context.Request.Questions],
            };

            for (int i = 0; i < answerCount; i++)
                response.Answers.Add(
                    new DnsResourceRecord(
                        DnsName.Parse("example.com."),
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet,
                        300,
                        new byte[] { 192, 0, 2, (byte)i }
                    )
                );

            return ValueTask.FromResult(DnsQueryResolution.Handled(response));
        }
    }

    /// <summary>
    ///     Discards domain events to keep tests focused on ordering at the signature hooks.
    /// </summary>
    private sealed class NoOpEventPublisher : IDnsServerEventPublisher
    {
        /// <summary>
        ///     Ignores the domain event without scheduling a subscriber.
        /// </summary>
        public void Publish(IDnsServerEvent domainEvent) { }
    }

    private static DnsMessage BuildQuery(bool signed, DnsEdnsOption cookieOption = null) =>
        new()
        {
            Id = 77,
            Opcode = DnsOpcodeEnum.Query,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse("example.com."),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
            Edns = cookieOption is null ? null : new DnsEdnsOptions(0, 4096, false, [cookieOption]),
            Tsig = signed
                ? new DnsTsigOptions(
                    DnsName.Parse("key.example."),
                    DnsTsigOptions.HmacSha256AlgorithmName,
                    1,
                    300,
                    RequestMac,
                    77,
                    DnsResponseCodeEnum.NoError,
                    []
                )
                : null,
        };

    private static async Task<DnsMessage> RunAsync(
        IDnsQueryResolver resolver,
        IDnsTransactionSignatureService signatureService,
        DnsMessage query,
        DnsCookieService cookieService = null
    )
    {
        TaskCompletionSource<byte[]> responseReceived = new();
        DnsQueryProcessingPipeline pipeline = new(
            new DnsQueryDispatcher([resolver], new NoOpEventPublisher()),
            new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                new DnsQueryProcessingPipelineOptions()
            ),
            NullLogger<DnsQueryProcessingPipeline>.Instance,
            cookieService: cookieService,
            transactionSignatureService: signatureService
        );
        await pipeline.StartAsync(CancellationToken.None);

        await pipeline.EnqueueAsync(
            new DnsInboundMessage(
                DnsMessageWriter.Write(query),
                DnsTransportProtocolEnum.Udp,
                RemoteAddress,
                (bytes, _) =>
                {
                    responseReceived.TrySetResult(bytes.ToArray());
                    return ValueTask.CompletedTask;
                }
            )
        );

        byte[] bytes = await responseReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await pipeline.StopAsync(CancellationToken.None);
        await pipeline.DisposeAsync();

        return DnsMessageReader.Read(bytes, out _);
    }

    /// <summary>
    ///     Signing observes the cookie option already attached to the answer and runs once per
    ///     verified request.
    /// </summary>
    [Fact]
    public async Task VerifiedRequest_IsSignedAfterTheCookieOptionIsAdded()
    {
        CountingResolver resolver = new(answerCount: 1);
        FakeSignatureService service = new(verified: true);
        DnsCookieService cookieService = new(
            Options.Create(new DnsCookieOptions { Enable = true, Require = false })
        );
        DnsEdnsOption clientCookie = new(
            (ushort)EdnsOptionCodeEnum.Cookie,
            Enumerable.Range(1, 8).Select(i => (byte)i).ToArray()
        );

        DnsMessage response = await RunAsync(
            resolver,
            service,
            BuildQuery(signed: true, clientCookie),
            cookieService
        );

        Assert.Equal(1, service.VerifyCount);
        Assert.Equal(1, service.SignCount);
        // The MAC covers the cookie option, so it has to be there when the reply is signed.
        Assert.True(service.InputHadCookie);
        Assert.NotNull(response.Tsig);
        Assert.Equal(new byte[] { 9, 9, 9 }, response.Tsig.Mac);
        Assert.True(resolver.SeenSignature is { IsVerified: true });
    }

    /// <summary>
    ///     A verification failure bypasses the resolver while still passing the NotAuthoritative
    ///     response to the signing hook.
    /// </summary>
    [Fact]
    public async Task FailedSignature_SkipsDispatchAndStillSignsTheErrorReply()
    {
        CountingResolver resolver = new(answerCount: 1);
        FakeSignatureService service = new(
            verified: false,
            error: DnsResponseCodeEnum.BadVersionOrBadSignature
        );

        DnsMessage response = await RunAsync(resolver, service, BuildQuery(signed: true));

        Assert.Equal(0, resolver.CallCount);
        Assert.Equal(1, service.SignCount);
        // The 4-bit header carries NOTAUTH; the extended error belongs in the TSIG record.
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, service.SignedInput.ResponseCode);
        Assert.Equal(DnsResponseCodeEnum.NotAuthoritative, response.ResponseCode);
        Assert.Empty(response.Answers);
        Assert.NotNull(response.Tsig);
    }

    /// <summary>
    ///     A malformed authentication field is mapped to FormatError at the signing boundary.
    /// </summary>
    [Fact]
    public async Task FailedSignatureWithAMalformedMac_IsAnsweredFormatError()
    {
        CountingResolver resolver = new(answerCount: 1);
        FakeSignatureService service = new(verified: false, error: DnsResponseCodeEnum.FormatError);

        await RunAsync(resolver, service, BuildQuery(signed: true));

        Assert.Equal(DnsResponseCodeEnum.FormatError, service.SignedInput.ResponseCode);
    }

    /// <summary>
    ///     The reserved signature bytes make the datagram exceed its budget, so truncation happens
    ///     before signing.
    /// </summary>
    [Fact]
    public async Task UdpAnswerThatFitsOnlyWithoutTheTsigRecord_IsTruncatedThenSigned()
    {
        // About 20 answers of 16 octets each: well inside 512 octets alone, over it once 200
        // octets are reserved for the signature.
        CountingResolver resolver = new(answerCount: 25);
        FakeSignatureService service = new(verified: true, signatureLength: 200);

        DnsMessage response = await RunAsync(resolver, service, BuildQuery(signed: true));

        Assert.True(service.InputWasTruncated);
        Assert.True(response.IsTruncated);
        Assert.Empty(response.Answers);
        Assert.NotNull(response.Tsig);
    }

    /// <summary>
    ///     If the datagram fits with its signature, all 25 answers reach the response.
    /// </summary>
    [Fact]
    public async Task UdpAnswerThatFitsWithTheTsigRecord_IsNotTruncated()
    {
        CountingResolver resolver = new(answerCount: 25);
        FakeSignatureService service = new(verified: true, signatureLength: 10);

        DnsMessage response = await RunAsync(resolver, service, BuildQuery(signed: true));

        Assert.False(response.IsTruncated);
        Assert.Equal(25, response.Answers.Count);
        Assert.NotNull(response.Tsig);
    }

    /// <summary>
    ///     An unsigned query does not call the signature hooks and produces no signature record.
    /// </summary>
    [Fact]
    public async Task UnsignedRequest_NeverReachesTheServiceAndIsNotSigned()
    {
        CountingResolver resolver = new(answerCount: 1);
        FakeSignatureService service = new(verified: true);

        DnsMessage response = await RunAsync(resolver, service, BuildQuery(signed: false));

        Assert.Equal(0, service.VerifyCount);
        Assert.Equal(0, service.SignCount);
        Assert.Null(resolver.SeenSignature);
        Assert.Null(response.Tsig);
        Assert.Single(response.Answers);
    }
}
