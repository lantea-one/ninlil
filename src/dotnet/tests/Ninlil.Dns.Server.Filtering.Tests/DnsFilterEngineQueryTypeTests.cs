using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Filtering.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering.Tests;

/// <summary>
///     Sends wire queries through the pipeline with a real filter engine and in-memory lists.
///     An empty dispatcher answers REFUSED if a query reaches resolution.
/// </summary>
public partial class DnsFilterEngineTests
{
    /// <summary>Records the event the query log receives for a policy reply.</summary>
    private sealed class AnswerRecorder : IDnsServerEventPublisher
    {
        /// <summary>The most recent answer published before the client callback.</summary>
        public DnsQueryAnsweredEvent Answer { get; private set; }

        /// <inheritdoc />
        public void Publish(IDnsServerEvent domainEvent)
        {
            if (domainEvent is DnsQueryAnsweredEvent answer)
                Answer = answer;
        }
    }

    /// <summary>
    ///     A type policy wins over a domain block for AAAA only. An A lookup for the
    ///     same name still follows the configured domain list mode.
    /// </summary>
    [Fact]
    public async Task Evaluate_ForABlockedQueryType_ReturnsNoData()
    {
        Fixture fixture = FixtureBlocking("tracker.example");
        fixture.Options.BlockedQueryTypes = [DnsResourceRecordTypeEnum.Aaaa];
        fixture.Options.SinkholeTimeToLiveSeconds = 37;
        AnswerRecorder events = new();
        await using DnsQueryProcessingPipeline pipeline = new(
            new DnsQueryDispatcher([], events),
            new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(
                new DnsQueryProcessingPipelineOptions()
            ),
            NullLogger<DnsQueryProcessingPipeline>.Instance,
            filterEngine: fixture.Engine,
            eventPublisher: events
        );
        await pipeline.StartAsync(CancellationToken.None);

        async Task<DnsMessage> QueryAsync(DnsResourceRecordTypeEnum type)
        {
            DnsMessage request = new()
            {
                Id = 43,
                RecursionDesired = true,
                CheckingDisabled = true,
                Questions =
                [
                    new DnsQuestion(DnsName.Parse("tracker.example"), type, DnsClassEnum.Internet),
                ],
                Edns = new DnsEdnsOptions(0, 1232, true, []),
            };
            TaskCompletionSource<byte[]> reply = new(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            await pipeline.EnqueueAsync(
                new DnsInboundMessage(
                    DnsMessageWriter.Write(request),
                    DnsTransportProtocolEnum.Udp,
                    DefaultClient,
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
            Assert.Equal(request.Id, response.Id);
            Assert.Equal(request.Questions, response.Questions);
            Assert.True(response.RecursionDesired);
            Assert.True(response.CheckingDisabled);
            return response;
        }

        try
        {
            DnsMessage noData = await QueryAsync(DnsResourceRecordTypeEnum.Aaaa);
            Assert.Equal(DnsResponseCodeEnum.NoError, noData.ResponseCode);
            Assert.Empty(noData.Answers);
            DnsResourceRecord soa = Assert.Single(noData.AuthorityRecords);
            Assert.Equal(DnsResourceRecordTypeEnum.Soa, soa.Type);
            Assert.Equal(37u, soa.TimeToLive);
            Assert.Equal(new byte[] { 0, 15 }, Assert.Single(noData.Edns.Options).Data);
            Assert.Equal(DnsAnswerSourceEnum.Blocked, events.Answer.AnswerSource);
            Assert.Equal(DnsBlockKindEnum.QueryType, events.Answer.BlockKind);
            Assert.Null(events.Answer.BlockListId);
            Assert.Equal(
                DnsResponseCodeEnum.NxDomain,
                (await QueryAsync(DnsResourceRecordTypeEnum.A)).ResponseCode
            );
            Assert.Equal(DnsBlockKindEnum.DomainList, events.Answer.BlockKind);
            fixture.Options.BlockedQueryTypes = [];
            Assert.Equal(
                DnsResponseCodeEnum.NxDomain,
                (await QueryAsync(DnsResourceRecordTypeEnum.Aaaa)).ResponseCode
            );
        }
        finally
        {
            await pipeline.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Type filtering honors live pauses and enablement regardless of the list response mode.</summary>
    [Theory]
    [InlineData(DnsFilterBlockResponseModeEnum.NxDomain)]
    [InlineData(DnsFilterBlockResponseModeEnum.NoData)]
    [InlineData(DnsFilterBlockResponseModeEnum.SinkholeAddress)]
    [InlineData(DnsFilterBlockResponseModeEnum.Refused)]
    public void QueryTypePolicy_WhenActive_AlwaysReturnsNoData(DnsFilterBlockResponseModeEnum mode)
    {
        Fixture fixture = new();
        DnsMessage query = new()
        {
            Questions =
            [
                new DnsQuestion(
                    DnsName.Parse("test.example"),
                    DnsResourceRecordTypeEnum.Aaaa,
                    DnsClassEnum.Internet
                ),
            ],
        };
        fixture.Options.BlockResponseMode = mode;
        Assert.Null(fixture.Engine.TryBuildQueryTypeResponse(query));
        fixture.Options.BlockedQueryTypes =
        [
            DnsResourceRecordTypeEnum.Https,
            DnsResourceRecordTypeEnum.Aaaa,
        ];
        fixture.Options.Enable = false;
        Assert.Null(fixture.Engine.TryBuildQueryTypeResponse(query));
        fixture.Options.Enable = true;
        fixture.Options.PausedUntilUtc = fixture.Clock.GetUtcNow().AddTicks(1);
        Assert.Null(fixture.Engine.TryBuildQueryTypeResponse(query));
        fixture.Clock.Advance(TimeSpan.FromTicks(1));
        DnsMessage answer = fixture.Engine.TryBuildQueryTypeResponse(query);
        Assert.Equal(DnsResponseCodeEnum.NoError, answer.ResponseCode);
        Assert.Empty(answer.Answers);
        Assert.Null(answer.Edns);
    }

    /// <summary>ANY is a literal query type. Other operations and malformed queries pass through.</summary>
    [Fact]
    public void QueryTypePolicy_WithAny_MatchesOnlyOrdinaryAnyQuestions()
    {
        Fixture fixture = new();
        fixture.Options.BlockedQueryTypes = [DnsResourceRecordTypeEnum.Any];
        DnsQuestion question = new(
            DnsName.Parse("test.example"),
            DnsResourceRecordTypeEnum.Any,
            DnsClassEnum.Internet
        );
        DnsMessage Check(DnsMessage request) => fixture.Engine.TryBuildQueryTypeResponse(request);
        Assert.NotNull(Check(new DnsMessage { Questions = [question] }));
        Assert.Null(
            Check(
                new DnsMessage
                {
                    Questions = [question with { Type = DnsResourceRecordTypeEnum.A }],
                }
            )
        );
        Assert.Null(
            Check(new DnsMessage { Questions = [question with { Class = DnsClassEnum.Chaos }] })
        );
        Assert.Null(
            Check(new DnsMessage { Questions = [question], Opcode = DnsOpcodeEnum.Update })
        );
        Assert.Null(
            Check(new DnsMessage { Questions = [question], Opcode = DnsOpcodeEnum.Notify })
        );
        Assert.Null(
            Check(
                new DnsMessage
                {
                    Questions = [question],
                    Edns = new DnsEdnsOptions(1, 1232, false, []),
                }
            )
        );
        Assert.Null(Check(new DnsMessage { Questions = [question], IsResponse = true }));
        Assert.Null(Check(new DnsMessage { Questions = [question, question] }));
        Assert.Null(Check(new DnsMessage()));
    }

    /// <summary>Manually configured protocol types must leave transfers and key handling alone.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.Opt)]
    [InlineData(DnsResourceRecordTypeEnum.TKey)]
    [InlineData(DnsResourceRecordTypeEnum.Tsig)]
    [InlineData(DnsResourceRecordTypeEnum.Axfr)]
    [InlineData(DnsResourceRecordTypeEnum.Ixfr)]
    [InlineData((DnsResourceRecordTypeEnum)65535)]
    public void QueryTypePolicy_ProtocolOrUndefinedType_DoesNotIntercept(
        DnsResourceRecordTypeEnum type
    )
    {
        Fixture fixture = new();
        fixture.Options.BlockedQueryTypes = [type];
        Assert.Null(
            fixture.Engine.TryBuildQueryTypeResponse(
                new DnsMessage
                {
                    Questions =
                    [
                        new DnsQuestion(DnsName.Parse("test.example"), type, DnsClassEnum.Internet),
                    ],
                }
            )
        );
    }
}
