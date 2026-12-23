using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Filtering;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.RateLimiting;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Core.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests;

/// <summary>
///     This class tests the drop contract of <see cref="DnsQueryProcessingPipeline" />: for every
///     message it takes off the queue it calls exactly one of the responder and
///     <see cref="DnsInboundMessage.OnDropped" />, with the right
///     <see cref="DnsQueryDropReasonEnum" />. It also covers the transport size limits
///     (<see cref="DnsInboundMessage.IsDatagram" /> and <see cref="DnsInboundMessage.MaxResponseOctets" />).
///     The pipeline runs in memory with fake resolver, limiter and filter engine; no socket is
///     involved. Each test awaits an outcome signal, never a fixed delay.
/// </summary>
public sealed class DnsQueryProcessingPipelineDropContractTests
{
    private static readonly IPAddress RemoteAddress = IPAddress.Parse("203.0.113.77");

    /// <summary>
    ///     Builds a response with a controlled answer count so tests can exercise response limits.
    /// </summary>
    private sealed class AnswerResolver(int recordCount) : IDnsQueryResolver
    {
        /// <summary>
        ///     Returns synthetic address answers for the received question.
        /// </summary>
        public ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            DnsMessage response = new()
            {
                Id = context.Request.Id,
                IsResponse = true,
                ResponseCode = DnsResponseCodeEnum.NoError,
                Questions = [.. context.Request.Questions],
            };

            for (int i = 0; i < recordCount; i++)
                response.Answers.Add(
                    new DnsResourceRecord(
                        DnsName.Parse("example.com."),
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet,
                        300,
                        new byte[] { 192, 0, 2, (byte)(i % 256) }
                    )
                );

            return ValueTask.FromResult(DnsQueryResolution.Handled(response));
        }
    }

    /// <summary>
    ///     Forces the resolution path to fail so the test can observe its terminal outcome.
    /// </summary>
    private sealed class ThrowingResolver : IDnsQueryResolver
    {
        /// <summary>
        ///     Raises the fixture exception when resolution is attempted.
        /// </summary>
        public ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        ) => throw new InvalidOperationException("resolver failure");
    }

    /// <summary>
    ///     Returns configurable address and subnet decisions without maintaining rate counters.
    /// </summary>
    private sealed class FixedRateLimiter(
        bool allow,
        DnsSubnetRateLimitDecisionEnum subnetDecision = DnsSubnetRateLimitDecisionEnum.Allow
    ) : IDnsRateLimiter
    {
        /// <summary>
        ///     Records the transport mode supplied by the pipeline's subnet check.
        /// </summary>
        public bool LastSubnetCheckWasUdp { get; private set; }

        /// <summary>
        ///     Supplies the configured per-address decision on every request.
        /// </summary>
        public ValueTask<bool> TryAcquireAsync(
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default
        ) => ValueTask.FromResult(allow);

        /// <summary>
        ///     Captures the datagram flag and supplies the configured subnet decision.
        /// </summary>
        public ValueTask<DnsSubnetRateLimitDecisionEnum> CheckSubnetLimitAsync(
            IPAddress remoteAddress,
            bool isUdp,
            CancellationToken stoppingToken = default
        )
        {
            LastSubnetCheckWasUdp = isUdp;
            return ValueTask.FromResult(subnetDecision);
        }
    }

    /// <summary>
    ///     Denies clients at the initial filter stage so later resolution is unnecessary.
    /// </summary>
    private sealed class DenyingFilterEngine : IDnsFilterEngine
    {
        /// <inheritdoc />
        public ValueTask<DnsDomainExplanation> ExplainDomainAsync(
            DnsName name,
            IPAddress client,
            string clientId,
            bool allLists,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <summary>
        ///     Returns the client denial that exercises the pipeline's drop callback.
        /// </summary>
        public ValueTask<DnsFilterDecision> EvaluateClientAsync(
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default,
            string clientId = null
        ) => ValueTask.FromResult(DnsFilterDecision.Denied("test denial"));

        /// <summary>
        ///     Provides the fixture's domain verdict if evaluation reaches that stage.
        /// </summary>
        public ValueTask<DnsFilterDecision> EvaluateDomainAsync(
            DnsName queriedName,
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default,
            string clientId = null
        ) => ValueTask.FromResult(DnsFilterDecision.Allowed);

        /// <summary>
        ///     Provides the fixture's response verdict if evaluation reaches that stage.
        /// </summary>
        public ValueTask<DnsFilterDecision> EvaluateResponseAsync(
            DnsMessage response,
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default,
            string clientId = null
        ) => ValueTask.FromResult(DnsFilterDecision.Allowed);

        /// <summary>
        ///     Returns the request as a placeholder because client denial is reported as a drop.
        /// </summary>
        public DnsMessage BuildDeniedResponse(DnsMessage request) => request;
    }

    /// <summary>
    ///     This class records what the pipeline did with one message: the reply bytes and the
    ///     drop reasons, each as a list so a test can assert "exactly once".
    /// </summary>
    private sealed class Outcome
    {
        private readonly TaskCompletionSource _settled = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        /// <summary>
        ///     Captures response bytes for assertions after the request reaches a terminal
        ///     outcome.
        /// </summary>
        public List<byte[]> Responses { get; } = [];

        /// <summary>
        ///     Captures terminal drop reasons so tests can verify the count and classification.
        /// </summary>
        public List<DnsQueryDropReasonEnum> Drops { get; } = [];

        /// <summary>
        ///     Waits for a response or drop with a deadline that turns a missing callback into a
        ///     failure.
        /// </summary>
        public Task Settled => _settled.Task.WaitAsync(TimeSpan.FromSeconds(5));

        /// <summary>
        ///     Copies reply bytes into fixture storage and signals completion.
        /// </summary>
        public ValueTask Respond(ReadOnlyMemory<byte> bytes, CancellationToken _)
        {
            lock (Responses)
                Responses.Add(bytes.ToArray());
            _settled.TrySetResult();
            return ValueTask.CompletedTask;
        }

        /// <summary>
        ///     Stores the drop reason without synthesizing a reply and signals completion.
        /// </summary>
        public void Drop(DnsQueryDropReasonEnum reason)
        {
            lock (Drops)
                Drops.Add(reason);
            _settled.TrySetResult();
        }
    }

    private static byte[] BuildQueryBytes() =>
        DnsMessageWriter.Write(
            new DnsMessage
            {
                Id = 42,
                RecursionDesired = true,
                Questions =
                {
                    new DnsQuestion(
                        DnsName.Parse("example.com."),
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet
                    ),
                },
            }
        );

    /// <summary>
    ///     This method runs one message through a fresh pipeline and returns once the pipeline
    ///     has replied or reported a drop. It then stops the pipeline (which waits for the
    ///     workers), so anything the pipeline would do after settling is also recorded.
    /// </summary>
    private static async Task<Outcome> RunAsync(
        IDnsQueryResolver resolver,
        byte[] requestBytes = null,
        DnsTransportProtocolEnum protocol = DnsTransportProtocolEnum.Udp,
        IDnsRateLimiter rateLimiter = null,
        IDnsFilterEngine filterEngine = null,
        Func<DnsInboundMessage, DnsInboundMessage> configure = null,
        ILogger<DnsQueryProcessingPipeline> logger = null
    )
    {
        DnsQueryProcessingPipeline pipeline = new(
            new DnsQueryDispatcher([resolver], new NoOpPublisher()),
            new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                new DnsQueryProcessingPipelineOptions { WorkerCount = 1 }
            ),
            logger ?? NullLogger<DnsQueryProcessingPipeline>.Instance,
            filterEngine,
            rateLimiter
        );
        await pipeline.StartAsync(CancellationToken.None);

        Outcome outcome = new();
        DnsInboundMessage message = new(
            requestBytes ?? BuildQueryBytes(),
            protocol,
            RemoteAddress,
            outcome.Respond
        )
        {
            OnDropped = outcome.Drop,
        };
        if (configure is not null)
            message = configure(message);

        await pipeline.EnqueueAsync(message);
        await outcome.Settled;

        await pipeline.StopAsync(CancellationToken.None);
        await pipeline.DisposeAsync();
        return outcome;
    }

    /// <summary>
    ///     Keeps the test independent of event-bus dispatch.
    /// </summary>
    private sealed class NoOpPublisher : Events.IDnsServerEventPublisher
    {
        /// <summary>
        ///     Ignores domain events because the test observes transport outcomes.
        /// </summary>
        public void Publish(Events.IDnsServerEvent domainEvent) { }
    }

    /// <summary>
    ///     A denied address quota produces one RateLimited notification and sends no DNS bytes.
    /// </summary>
    [Fact]
    public async Task APerIpRateLimitDropsOnceWithRateLimitedAndNeverResponds()
    {
        Outcome outcome = await RunAsync(
            new AnswerResolver(1),
            rateLimiter: new FixedRateLimiter(false)
        );

        Assert.Equal([DnsQueryDropReasonEnum.RateLimited], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    /// <summary>
    ///     A subnet decision to drop reports the subnet-specific reason exactly once.
    /// </summary>
    [Fact]
    public async Task ASubnetDropReportsSubnetRateLimitedOnceAndNeverResponds()
    {
        Outcome outcome = await RunAsync(
            new AnswerResolver(1),
            rateLimiter: new FixedRateLimiter(true, DnsSubnetRateLimitDecisionEnum.Drop)
        );

        Assert.Equal([DnsQueryDropReasonEnum.SubnetRateLimited], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    /// <summary>
    ///     Client filtering settles the request as denied without emitting a synthesized DNS
    ///     response.
    /// </summary>
    [Fact]
    public async Task ADeniedClientReportsClientDeniedOnceAndNeverResponds()
    {
        Outcome outcome = await RunAsync(
            new AnswerResolver(1),
            filterEngine: new DenyingFilterEngine()
        );

        Assert.Equal([DnsQueryDropReasonEnum.ClientDenied], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    // One TKEY question and an additional TKEY with a complete header. The key length
    // claims two bytes where only one remains, even when RDLENGTH fits the packet.
    private const string TruncatedTkey =
        "123401000001000000000001036B65790000F900FFC00C00F900FF000000000010"
        + "000000000000000000000300000002AA";

    /// <summary>Checks the reply when either the outer length or the embedded key overruns the record.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task EnqueueAsync_TruncatedTkeyData_AnswersFormatErrorWithoutEchoingTheKey(
        int missing
    )
    {
        byte[] query = Convert.FromHexString(TruncatedTkey);
        Outcome outcome = await RunAsync(new ThrowingResolver(), query[..^missing]);

        Assert.Empty(outcome.Drops);
        byte[] reply = Assert.Single(outcome.Responses);
        Assert.Equal(Convert.FromHexString("123481010000000000000000"), reply);
    }

    /// <summary>Checks that a broken response or unrelated question cannot elicit a reply.</summary>
    [Theory]
    [InlineData(2, 0x81)]
    [InlineData(18, 1)]
    public async Task EnqueueAsync_MalformedRecordOutsideATkeyQuery_DropsTheMessage(
        int offset,
        byte value
    )
    {
        byte[] packet = Convert.FromHexString(TruncatedTkey);
        packet[offset] = value;
        Outcome outcome = await RunAsync(new ThrowingResolver(), packet);

        Assert.Equal([DnsQueryDropReasonEnum.Malformed], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    /// <summary>Checks that even an error header must fit the transport.</summary>
    [Fact]
    public async Task EnqueueAsync_TkeyErrorExceedsTransportLimit_DropsTheReply()
    {
        Outcome outcome = await RunAsync(
            new ThrowingResolver(),
            Convert.FromHexString(TruncatedTkey),
            configure: message => message with { MaxResponseOctets = 11 }
        );
        Assert.Equal([DnsQueryDropReasonEnum.ResponseTooLarge], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    /// <summary>Checks that client access rules run before a TKEY format error can reveal the server.</summary>
    [Fact]
    public async Task EnqueueAsync_DeniedClientWithMalformedTkey_DropsTheQuery()
    {
        Outcome outcome = await RunAsync(
            new ThrowingResolver(),
            Convert.FromHexString(TruncatedTkey),
            filterEngine: new DenyingFilterEngine()
        );
        Assert.Equal([DnsQueryDropReasonEnum.ClientDenied], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    /// <summary>
    ///     A malformed packet cannot reach normal reply generation and reports a single malformed
    ///     outcome.
    /// </summary>
    [Fact]
    public async Task AMalformedMessageReportsMalformedOnceAndNeverResponds()
    {
        Outcome outcome = await RunAsync(new AnswerResolver(1), requestBytes: [1, 2, 3]);

        Assert.Equal([DnsQueryDropReasonEnum.Malformed], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    /// <summary>
    ///     Invalid input is visible at debug level without generating warning logs.
    /// </summary>
    [Fact]
    public async Task AMalformedMessageIsLoggedAtDebugAndNeverAtWarning()
    {
        CapturingLogger<DnsQueryProcessingPipeline> logger = new();

        await RunAsync(new AnswerResolver(1), requestBytes: [1, 2, 3], logger: logger);

        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Debug);
        Assert.DoesNotContain(logger.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    /// <summary>
    ///     A DNS name over the wire length limit leaves no response and logs at most debug.
    /// </summary>
    [Fact]
    public async Task AQueryWithA256OctetNameReportsMalformedAndLogsNothingAboveDebug()
    {
        // Header (one question) + four labels of 63, 63, 63 and 62 octets (256 with the root) +
        // QTYPE A + QCLASS IN.
        List<byte> request = [0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0];
        foreach (int length in new[] { 63, 63, 63, 62 })
        {
            request.Add((byte)length);
            request.AddRange(Enumerable.Repeat((byte)'a', length));
        }

        request.AddRange([0, 0, 1, 0, 1]);
        CapturingLogger<DnsQueryProcessingPipeline> logger = new();

        Outcome outcome = await RunAsync(
            new AnswerResolver(1),
            requestBytes: [.. request],
            logger: logger
        );

        Assert.Equal([DnsQueryDropReasonEnum.Malformed], outcome.Drops);
        Assert.Empty(outcome.Responses);
        Assert.DoesNotContain(logger.Entries, entry => entry.Level > LogLevel.Debug);
    }

    /// <summary>
    ///     A resolver exception cannot produce a second outcome or an ordinary reply.
    /// </summary>
    [Fact]
    public async Task AThrowingResolverReportsFailedOnceAndNeverResponds()
    {
        Outcome outcome = await RunAsync(new ThrowingResolver());

        Assert.Equal([DnsQueryDropReasonEnum.Failed], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    /// <summary>
    ///     A normal resolution reaches the response callback without also reaching the drop
    ///     callback.
    /// </summary>
    [Fact]
    public async Task AnAnsweredQueryRespondsOnceAndNeverReportsADrop()
    {
        Outcome outcome = await RunAsync(new AnswerResolver(1));

        Assert.Single(outcome.Responses);
        Assert.Empty(outcome.Drops);
    }

    /// <summary>
    ///     A subnet decision to send a truncated reply counts as delivered response bytes.
    /// </summary>
    [Fact]
    public async Task ASubnetTruncatedReplyCountsAsAResponseNotADrop()
    {
        Outcome outcome = await RunAsync(
            new AnswerResolver(1),
            rateLimiter: new FixedRateLimiter(true, DnsSubnetRateLimitDecisionEnum.RespondTruncated)
        );

        Assert.Single(outcome.Responses);
        Assert.Empty(outcome.Drops);
    }

    /// <summary>
    ///     A request can finish on the drop path even if its caller supplies no drop callback.
    /// </summary>
    [Fact]
    public async Task AMessageWithoutADropNotifierStillCompletesWhenDropped()
    {
        // UDP supplies no notifier; the pipeline must not fail on the missing delegate.
        Outcome outcome = new();
        DnsQueryProcessingPipeline pipeline = new(
            new DnsQueryDispatcher([new AnswerResolver(1)], new NoOpPublisher()),
            new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                new DnsQueryProcessingPipelineOptions { WorkerCount = 1 }
            ),
            NullLogger<DnsQueryProcessingPipeline>.Instance,
            rateLimiter: new FixedRateLimiter(false)
        );
        await pipeline.StartAsync(CancellationToken.None);

        await pipeline.EnqueueAsync(
            new DnsInboundMessage(
                BuildQueryBytes(),
                DnsTransportProtocolEnum.Udp,
                RemoteAddress,
                outcome.Respond
            )
        );

        // A second message proves the worker is still alive after the first was dropped.
        await pipeline.EnqueueAsync(
            new DnsInboundMessage(
                BuildQueryBytes(),
                DnsTransportProtocolEnum.Udp,
                RemoteAddress,
                outcome.Respond
            )
            {
                OnDropped = outcome.Drop,
            }
        );
        await outcome.Settled;

        Assert.Single(outcome.Drops);
        await pipeline.StopAsync(CancellationToken.None);
        await pipeline.DisposeAsync();
    }

    /// <summary>
    ///     The datagram response respects the caller's byte cap and sets the truncation flag.
    /// </summary>
    [Fact]
    public async Task MaxResponseOctetsTruncatesADatagramReplyToFit()
    {
        Outcome outcome = await RunAsync(
            new AnswerResolver(50),
            configure: message => message with { MaxResponseOctets = 100 }
        );

        byte[] reply = Assert.Single(outcome.Responses);
        Assert.True(reply.Length <= 100);
        Assert.True(DnsMessageReader.Read(reply, out _).IsTruncated);
        Assert.Empty(outcome.Drops);
    }

    /// <summary>
    ///     If even the reduced message exceeds the cap, the caller receives the size drop reason
    ///     and no bytes.
    /// </summary>
    [Fact]
    public async Task ACapSmallerThanEvenATruncatedReplyDropsWithResponseTooLarge()
    {
        Outcome outcome = await RunAsync(
            new AnswerResolver(50),
            configure: message => message with { MaxResponseOctets = 10 }
        );

        Assert.Equal([DnsQueryDropReasonEnum.ResponseTooLarge], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    /// <summary>
    ///     An oversized stream response is dropped because datagram truncation does not apply.
    /// </summary>
    [Fact]
    public async Task ACapOnAStreamTransportDropsAnOversizedReplyInsteadOfTruncatingIt()
    {
        Outcome outcome = await RunAsync(
            new AnswerResolver(50),
            protocol: DnsTransportProtocolEnum.Tcp,
            configure: message => message with { MaxResponseOctets = 100 }
        );

        Assert.Equal([DnsQueryDropReasonEnum.ResponseTooLarge], outcome.Drops);
        Assert.Empty(outcome.Responses);
    }

    /// <summary>
    ///     The transport framing flag controls whether a large response is truncated independently
    ///     of the protocol enum.
    /// </summary>
    [Fact]
    public async Task NotBeingADatagramSkipsTruncationEvenOnTheUdpProtocolValue()
    {
        // 200 A records are about 3.4 KB, far over the 512-octet default for a UDP client.
        Outcome truncated = await RunAsync(new AnswerResolver(200));
        Outcome whole = await RunAsync(
            new AnswerResolver(200),
            configure: message => message with { IsDatagram = false }
        );

        Assert.True(DnsMessageReader.Read(Assert.Single(truncated.Responses), out _).IsTruncated);

        DnsMessage full = DnsMessageReader.Read(Assert.Single(whole.Responses), out _);
        Assert.False(full.IsTruncated);
        Assert.Equal(200, full.Answers.Count);
    }

    /// <summary>
    ///     The rate limiter receives the actual framing mode instead of inferring it from the
    ///     protocol label.
    /// </summary>
    [Fact]
    public async Task TheSubnetCheckUsesIsDatagramNotTheProtocolValue()
    {
        FixedRateLimiter dnsCryptLike = new(true);
        await RunAsync(
            new AnswerResolver(1),
            protocol: DnsTransportProtocolEnum.DnsCrypt,
            rateLimiter: dnsCryptLike,
            configure: message => message with { IsDatagram = true }
        );
        Assert.True(dnsCryptLike.LastSubnetCheckWasUdp);

        FixedRateLimiter tcpLike = new(true);
        await RunAsync(
            new AnswerResolver(1),
            protocol: DnsTransportProtocolEnum.Udp,
            rateLimiter: tcpLike,
            configure: message => message with { IsDatagram = false }
        );
        Assert.False(tcpLike.LastSubnetCheckWasUdp);
    }
}
