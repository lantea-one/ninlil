using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.ClientSchedule;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Filtering;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Core.Rewrites;
using Ninlil.Dns.Server.Core.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests;

/// <summary>
///     Runs the query pipeline with fake policies and a real dispatcher, captures its answered
///     event, and compares the reported outcome with the response sent to the client.
/// </summary>
public sealed class DnsQueryProcessingPipelineOutcomeTests
{
    private static readonly DnsName QueryName = DnsName.Parse("advertisements.example.");
    private static readonly DnsName TargetName = DnsName.Parse("target.example.");
    private static readonly IPAddress ClientAddress = IPAddress.Parse("203.0.113.90");
    private static readonly Guid BlockListId = Guid.Parse("a314c65f-4f0a-4b50-bc22-368ba9422ea1");

    /// <summary>Checks that an Ads match survives the domain filter's early reply path.</summary>
    [Fact]
    public async Task AnsweredEvent_ForBlockedDomain_ReportsTheWinningListAndRule()
    {
        (DnsMessage reply, DnsQueryAnsweredEvent answered) = await RunQueryAsync(
            filterEngine: new FixedFilter(DnsFilterMatchKindEnum.DomainList)
        );

        Assert.Equal(DnsResponseCodeEnum.NxDomain, reply.ResponseCode);
        Assert.Equal(reply.ResponseCode, answered.ResponseCode);
        Assert.Equal(DnsAnswerSourceEnum.Blocked, answered.AnswerSource);
        Assert.Equal(DnsBlockKindEnum.DomainList, answered.BlockKind);
        Assert.Equal(BlockListId, answered.BlockListId);
        Assert.Equal("Ads", answered.BlockListName);
        Assert.Equal("advertisements.example", answered.BlockRule);
    }

    /// <summary>Checks that an UPDATE retains its opcode and a positive processing duration.</summary>
    [Fact]
    public async Task AnsweredEvent_ForAnUpdate_ReportsUpdateOpcodeAndProcessingTime()
    {
        (DnsMessage reply, DnsQueryAnsweredEvent answered) = await RunQueryAsync(
            DnsOpcodeEnum.Update
        );

        Assert.Equal(DnsOpcodeEnum.Update, reply.Opcode);
        Assert.Equal(reply.Opcode, answered.Opcode);
        Assert.True(answered.ElapsedMicroseconds > 0);
    }

    /// <summary>Checks that a long answer carries useful text within the query-log budget.</summary>
    [Fact]
    public async Task AnsweredEvent_ForFortyAddresses_ReportsBoundedPresentationAndAuthenticData()
    {
        (DnsMessage reply, DnsQueryAnsweredEvent answered) = await RunQueryAsync(
            answerCount: 40,
            summaryPolicy: new SummaryPolicy(true)
        );

        Assert.Equal(40, reply.Answers.Count);
        Assert.Equal(reply.Answers.Count, answered.AnswerCount);
        Assert.True(reply.AuthenticData);
        Assert.True(answered.IsAuthenticData);
        Assert.NotNull(answered.AnswerSummary);
        Assert.Matches(@"\b192\.0\.2\.1\b", answered.AnswerSummary);
        Assert.InRange(answered.AnswerSummary.Length, 1, 512);
        Assert.DoesNotContain("192.0.2.40", answered.AnswerSummary);
    }

    /// <summary>Ensures logging policy can omit the summary while an address is still sent.</summary>
    [Fact]
    public async Task AnsweredEvent_WithoutSummaryDemand_LeavesSummaryEmpty()
    {
        (DnsMessage reply, DnsQueryAnsweredEvent answered) = await RunQueryAsync(
            answerCount: 1,
            summaryPolicy: new SummaryPolicy(false)
        );

        Assert.Single(reply.Answers);
        Assert.Null(answered.AnswerSummary);
    }

    /// <summary>Checks an active schedule reports the decision without a fabricated list.</summary>
    [Fact]
    public async Task AnsweredEvent_ForBlockedSchedule_ReportsScheduleWithoutListMetadata()
    {
        (DnsMessage reply, DnsQueryAnsweredEvent answered) = await RunQueryAsync(
            scheduleEngine: new ActiveSchedule()
        );

        Assert.Equal(DnsResponseCodeEnum.NxDomain, reply.ResponseCode);
        Assert.Equal(DnsAnswerSourceEnum.Blocked, answered.AnswerSource);
        Assert.Equal(DnsBlockKindEnum.Schedule, answered.BlockKind);
        Assert.Null(answered.BlockListId);
        Assert.Null(answered.BlockListName);
        Assert.Null(answered.BlockRule);
    }

    /// <summary>
    ///     Ensures a post-resolution denial replaces provenance and authenticity from the
    ///     rejected answer, without publishing any of that answer's addresses as reply text.
    /// </summary>
    [Fact]
    public async Task AnsweredEvent_ForBlockedResponse_ReportsTheDenialInsteadOfTheForwarder()
    {
        (DnsMessage reply, DnsQueryAnsweredEvent answered) = await RunQueryAsync(
            answerCount: 1,
            filterEngine: new FixedFilter(DnsFilterMatchKindEnum.ResponseAddress),
            summaryPolicy: new SummaryPolicy(true)
        );

        Assert.Equal(DnsResponseCodeEnum.NxDomain, reply.ResponseCode);
        Assert.Equal(DnsAnswerSourceEnum.Blocked, answered.AnswerSource);
        Assert.Equal(DnsBlockKindEnum.ResponseAddress, answered.BlockKind);
        Assert.Equal("192.0.2.1", answered.BlockRule);
        Assert.Null(answered.Upstream);
        Assert.False(answered.IsAuthenticData);
        Assert.Null(answered.AnswerSummary);
    }

    /// <summary>Checks that resolving a CNAME target keeps the client's source as Rewrite.</summary>
    [Fact]
    public async Task AnsweredEvent_ForCnameRewriteWithForwardedTarget_ReportsRewrite()
    {
        (DnsMessage reply, DnsQueryAnsweredEvent answered) = await RunQueryAsync(
            answerCount: 1,
            rewriteEngine: new AliasRewrite()
        );

        Assert.Equal(2, reply.Answers.Count);
        Assert.Equal(DnsResourceRecordTypeEnum.Cname, reply.Answers[0].Type);
        Assert.Equal(DnsResourceRecordTypeEnum.A, reply.Answers[1].Type);
        Assert.Equal(DnsAnswerSourceEnum.Rewrite, answered.AnswerSource);
        Assert.Null(answered.Upstream);
    }

    /// <summary>Rebind filtering preserves the upstream identity and reports only records sent to the client.</summary>
    [Fact]
    public async Task AnsweredEvent_ForMixedRebindAnswer_ReportsFilteredSummaryAndSource()
    {
        (DnsMessage reply, DnsQueryAnsweredEvent answered) = await RunQueryAsync(
            answerCount: 2,
            summaryPolicy: new SummaryPolicy(true),
            guard: new LocalNetworkGuard(
                new StaticOptionsMonitor<DnsHygieneOptions>(new() { RebindProtection = true }),
                []
            )
        );
        Assert.Single(reply.Answers);
        Assert.Equal(DnsBlockKindEnum.Rebind, answered.BlockKind);
        Assert.Equal(DnsAnswerSourceEnum.Forwarder, answered.AnswerSource);
        Assert.Equal("Test forwarder", answered.Upstream);
        Assert.False(answered.IsAuthenticData);
        Assert.Contains("192.0.2.2", answered.AnswerSummary);
        Assert.DoesNotContain("10.0.2.1", answered.AnswerSummary);
    }

    private static async Task<(DnsMessage Reply, DnsQueryAnsweredEvent Answered)> RunQueryAsync(
        DnsOpcodeEnum opcode = DnsOpcodeEnum.Query,
        int answerCount = 0,
        IDnsFilterEngine filterEngine = null,
        IDnsClientScheduleEngine scheduleEngine = null,
        IDnsRewriteEngine rewriteEngine = null,
        IDnsAnswerSummaryPolicy summaryPolicy = null,
        LocalNetworkGuard guard = null
    )
    {
        DnsMessage request = new()
        {
            Id = 99,
            Opcode = opcode,
            RecursionDesired = true,
            Questions =
            [
                new(
                    QueryName,
                    opcode == DnsOpcodeEnum.Update
                        ? DnsResourceRecordTypeEnum.Soa
                        : DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            ],
        };
        CapturedEvents events = new();
        DnsQueryDispatcher dispatcher = new([new FixedResolver(answerCount, guard)], events);
        await using DnsQueryProcessingPipeline pipeline = new(
            dispatcher,
            new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                new DnsQueryProcessingPipelineOptions()
            ),
            NullLogger<DnsQueryProcessingPipeline>.Instance,
            filterEngine: filterEngine,
            rewriteEngine: rewriteEngine,
            scheduleEngine: scheduleEngine,
            eventPublisher: events,
            answerSummaryPolicy: summaryPolicy
        );

        // A stream carries all forty records without activating the UDP size or amplification limit.
        TaskCompletionSource<byte[]> reply = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        await pipeline.StartAsync(CancellationToken.None);
        try
        {
            await pipeline.EnqueueAsync(
                new DnsInboundMessage(
                    DnsMessageWriter.Write(request),
                    DnsTransportProtocolEnum.Tcp,
                    ClientAddress,
                    (bytes, _) =>
                    {
                        reply.TrySetResult(bytes.ToArray());
                        return ValueTask.CompletedTask;
                    }
                )
            );

            DnsMessage response = DnsMessageReader.Read(
                await reply.Task.WaitAsync(TimeSpan.FromSeconds(5))
            );
            return (response, Assert.Single(events.Answered));
        }
        finally
        {
            await pipeline.StopAsync(CancellationToken.None);
        }
    }

    private static DnsMessage ReplyTo(DnsMessage request, DnsResponseCodeEnum code) =>
        new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            RecursionDesired = request.RecursionDesired,
            ResponseCode = code,
            Questions = [.. request.Questions],
        };

    /// <summary>Captures events emitted before the response callback completes.</summary>
    private sealed class CapturedEvents : IDnsServerEventPublisher
    {
        /// <summary>The answered events for the enqueued query.</summary>
        public List<DnsQueryAnsweredEvent> Answered { get; } = [];

        /// <inheritdoc />
        public void Publish(IDnsServerEvent domainEvent)
        {
            if (domainEvent is DnsQueryAnsweredEvent answered)
                Answered.Add(answered);
        }
    }

    /// <summary>Produces a fixed set of authenticated A records on the forwarded path.</summary>
    private sealed class FixedResolver(int answerCount, LocalNetworkGuard guard) : IDnsQueryResolver
    {
        /// <inheritdoc />
        public ValueTask<DnsQueryResolution> TryResolveAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            DnsMessage response = ReplyTo(context.Request, DnsResponseCodeEnum.NoError);
            if (context.Request.Opcode == DnsOpcodeEnum.Query)
                context.Outcome.SetSource(DnsAnswerSourceEnum.Forwarder, "Test forwarder");
            response.AuthenticData = answerCount > 0;
            DnsName name = context.Request.Questions[0].Name;
            for (int address = 1; address <= answerCount; address++)
                response.Answers.Add(
                    new(
                        name,
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet,
                        300,
                        [guard != null && address == 1 ? (byte)10 : (byte)192, 0, 2, (byte)address]
                    )
                );

            return ValueTask.FromResult(
                DnsQueryResolution.Handled(
                    guard?.FilterUpstreamAnswer(context, response) ?? response
                )
            );
        }
    }

    /// <summary>Denies either the requested domain or the resolver's response.</summary>
    private sealed class FixedFilter(DnsFilterMatchKindEnum kind) : IDnsFilterEngine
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
        ///     Allows client-level evaluation through so the case can exercise domain or response filtering.
        /// </summary>
        public ValueTask<DnsFilterDecision> EvaluateClientAsync(
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default,
            string clientId = null
        ) => ValueTask.FromResult(DnsFilterDecision.Allowed);

        /// <inheritdoc />
        public ValueTask<DnsFilterDecision> EvaluateDomainAsync(
            DnsName queriedName,
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default,
            string clientId = null
        ) =>
            ValueTask.FromResult(
                kind == DnsFilterMatchKindEnum.DomainList
                    ? DnsFilterDecision.Denied(
                        kind,
                        BlockListId,
                        "Ads",
                        "advertisements.example",
                        "matched"
                    )
                    : DnsFilterDecision.Allowed
            );

        /// <inheritdoc />
        public ValueTask<DnsFilterDecision> EvaluateResponseAsync(
            DnsMessage response,
            IPAddress remoteAddress,
            CancellationToken stoppingToken = default,
            string clientId = null
        ) =>
            ValueTask.FromResult(
                kind == DnsFilterMatchKindEnum.ResponseAddress
                    ? DnsFilterDecision.Denied(kind, BlockListId, "Ads", "192.0.2.1", "matched")
                    : DnsFilterDecision.Allowed
            );

        /// <inheritdoc />
        public DnsMessage BuildDeniedResponse(DnsMessage request) =>
            ReplyTo(request, DnsResponseCodeEnum.NxDomain);
    }

    /// <summary>Applies an active schedule assigned to a client.</summary>
    private sealed class ActiveSchedule : IDnsClientScheduleEngine
    {
        /// <inheritdoc />
        public ValueTask<DnsClientScheduleDecision> EvaluateAsync(
            IPAddress remoteAddress,
            DateTimeOffset nowUtc,
            CancellationToken stoppingToken = default
        ) =>
            ValueTask.FromResult(
                DnsClientScheduleDecision.Blocked(
                    DnsClientScheduleMatchKindEnum.Schedule,
                    "bedtime"
                )
            );
    }

    /// <summary>Returns a configured alias whose address the pipeline has to look up.</summary>
    private sealed class AliasRewrite : IDnsRewriteEngine
    {
        /// <inheritdoc />
        public ValueTask<DnsMessage> TryBuildResponseAsync(
            DnsMessage request,
            IPAddress remoteAddress = null,
            CancellationToken stoppingToken = default
        )
        {
            DnsMessage response = ReplyTo(request, DnsResponseCodeEnum.NoError);
            response.Answers.Add(
                new(
                    QueryName,
                    DnsResourceRecordTypeEnum.Cname,
                    DnsClassEnum.Internet,
                    300,
                    DnsRecordDataCodecRegistry.Encode(
                        DnsResourceRecordTypeEnum.Cname,
                        new CnameRecordData(TargetName)
                    )
                )
            );
            return ValueTask.FromResult(response);
        }
    }

    /// <summary>Controls whether the test consumer requests presentation text.</summary>
    private sealed record SummaryPolicy(bool Enabled) : IDnsAnswerSummaryPolicy;
}
