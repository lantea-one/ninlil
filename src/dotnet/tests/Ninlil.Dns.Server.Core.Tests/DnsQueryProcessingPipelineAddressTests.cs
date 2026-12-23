using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Events.Broker;
using Ninlil.Dns.Server.Core.Pipeline;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Core.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests;

/// <summary>
///     Feeds wire queries through the pipeline with a fixed dispatcher and checks the address
///     snapshot available to subscribers when the transport receives the final reply.
/// </summary>
public sealed class DnsQueryProcessingPipelineAddressTests
{
    private static readonly DnsName Name = DnsName.Parse("www.example.");
    private static readonly DnsName Alias = DnsName.Parse("alias.example.");
    private static readonly DnsName Target = DnsName.Parse("target.example.");

    /// <summary>A local policy sees addresses without enabling answer text or broker disclosure.</summary>
    [Fact]
    public async Task AnsweredEvent_WithLocalDemand_CapturesOnlyMatchingAddressesOffTheBroker()
    {
        DnsMessage response = Reply(
            Address(Name, "192.0.2.1"),
            Address(Name, "192.0.2.1"),
            Address(Target, "192.0.2.2"),
            Address(Name, "2001:db8::1"),
            new(Name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Chaos, 60, [192, 0, 2, 3]),
            new(Name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet, 60, [192, 0, 2])
        );
        response.AuthorityRecords.Add(Address(Name, "192.0.2.4"));
        response.AdditionalRecords.Add(Address(Name, "192.0.2.5"));
        DnsQueryAnsweredEvent answered = await RunAsync(response);
        Assert.Null(answered.AnswerSummary);
        Assert.Equal(6, answered.AnswerCount);
        Assert.Equal(IPAddress.Parse("192.0.2.1"), Assert.Single(answered.LocalAnswerAddresses));

        DnsServerEventEnvelope envelope = DnsServerEventEnvelopeCodec.Encode(
            answered,
            Guid.NewGuid()
        );
        Assert.DoesNotContain(
            "LocalAnswerAddresses",
            envelope.PayloadJson,
            StringComparison.OrdinalIgnoreCase
        );
        Assert.DoesNotContain("192.0.2.1", envelope.PayloadJson);
        Assert.True(DnsServerEventEnvelopeCodec.TryDecode(envelope, out IDnsServerEvent decoded));
        Assert.Empty(Assert.IsType<DnsQueryAnsweredEvent>(decoded).LocalAnswerAddresses);
    }

    /// <summary>Only a chain beginning at the question can supply addresses, in any record order.</summary>
    [Fact]
    public async Task AnsweredEvent_ForAnAlias_FollowsOnlyTheReachableChain()
    {
        DnsMessage response = Reply(
            Address(Target, "2001:db8::42"),
            Cname(Alias, Target),
            Address(DnsName.Parse("unrelated.example."), "2001:db8::99"),
            Cname(Name, Alias)
        );
        DnsQueryAnsweredEvent answered = await RunAsync(
            response,
            type: DnsResourceRecordTypeEnum.Aaaa
        );
        Assert.Equal(IPAddress.Parse("2001:db8::42"), Assert.Single(answered.LocalAnswerAddresses));
    }

    /// <summary>Cycles, conflicting targets and malformed CNAME data cannot authorize addresses.</summary>
    [Fact]
    public async Task AnsweredEvent_ForInvalidAliasChains_CapturesNothing()
    {
        DnsResourceRecord target = Address(Target, "192.0.2.1");
        foreach (
            DnsMessage response in new[]
            {
                Reply(Cname(Name, Alias), Cname(Alias, Name), target),
                Reply(Cname(Name, Alias), Cname(Name, Target), target),
                Reply(Cname(Name, Target), Address(Name, "192.0.2.2"), target),
                Reply(
                    new(
                        Name,
                        DnsResourceRecordTypeEnum.Cname,
                        DnsClassEnum.Internet,
                        60,
                        [.. Target.ToUncompressedWireBytes(), 0]
                    ),
                    target
                ),
            }
        )
            Assert.Empty((await RunAsync(response)).LocalAnswerAddresses);
    }

    /// <summary>The address budget is independent of the answer count and summary limit.</summary>
    [Fact]
    public async Task AnsweredEvent_ForALargeAnswer_CapsDistinctAddresses()
    {
        DnsMessage response = Reply(Address(Name, "2001:db8::1"));
        for (int i = 1; i <= 70; i++)
            response.Answers.Add(Address(Name, $"192.0.2.{i}"));
        DnsQueryAnsweredEvent answered = await RunAsync(
            response,
            type: DnsResourceRecordTypeEnum.Any
        );
        Assert.Equal(71, answered.AnswerCount);
        Assert.Equal(64, answered.LocalAnswerAddresses.Count);
        Assert.Contains(IPAddress.Parse("2001:db8::1"), answered.LocalAnswerAddresses);
        Assert.Contains(IPAddress.Parse("192.0.2.63"), answered.LocalAnswerAddresses);
    }

    /// <summary>Neither an absent policy nor a policy declining this question requests a snapshot.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnsweredEvent_WithoutMatchingDemand_CapturesNothing(bool registered)
    {
        DnsQueryAnsweredEvent answered = await RunAsync(
            Reply(Address(Name, "192.0.2.1")),
            registered: registered,
            match: Target
        );
        Assert.Empty(answered.LocalAnswerAddresses);
    }

    /// <summary>The original summary survives UDP truncation or a stream transport size drop.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnsweredEvent_WhenTransportCannotCarryRecords_OmitsOnlyTheSnapshot(
        bool datagram
    )
    {
        DnsMessage response = Reply(Address(Name, "192.0.2.1"));
        int limit = DnsMessageWriter.Write(response).Length - 1;
        DnsQueryAnsweredEvent answered = await RunAsync(
            response,
            datagram: datagram,
            limit: limit,
            summary: true
        );
        Assert.Equal(1, answered.AnswerCount);
        Assert.Contains("192.0.2.1", answered.AnswerSummary);
        Assert.Empty(answered.LocalAnswerAddresses);
    }

    /// <summary>Sinkholes and unsuccessful or incomplete answers cannot supply local addresses.</summary>
    [Fact]
    public async Task AnsweredEvent_ForBlockedOrIncompleteReplies_CapturesNothing()
    {
        DnsMessage response = Reply(Address(Name, "192.0.2.1"));
        Assert.Empty(
            (await RunAsync(response, source: DnsAnswerSourceEnum.Blocked)).LocalAnswerAddresses
        );
        response.IsTruncated = true;
        Assert.Empty((await RunAsync(response)).LocalAnswerAddresses);
        response.IsTruncated = false;
        response.ResponseCode = DnsResponseCodeEnum.NxDomain;
        Assert.Empty((await RunAsync(response)).LocalAnswerAddresses);
    }

    /// <summary>Only Internet-class address lookups and ANY can supply addresses.</summary>
    [Theory]
    [InlineData(DnsResourceRecordTypeEnum.Axfr)]
    [InlineData(DnsResourceRecordTypeEnum.Ixfr)]
    [InlineData(DnsResourceRecordTypeEnum.TKey)]
    [InlineData(DnsResourceRecordTypeEnum.MX)]
    public async Task AnsweredEvent_ForOtherQuestionTypes_CapturesNothing(
        DnsResourceRecordTypeEnum type
    )
    {
        DnsQueryAnsweredEvent answered = await RunAsync(Reply(Address(Name, "192.0.2.1")), type);
        Assert.Empty(answered.LocalAnswerAddresses);
    }

    private static DnsMessage Reply(params DnsResourceRecord[] answers) =>
        new() { IsResponse = true, Answers = [.. answers] };

    // RFC 1035 §3.4.1 and RFC 3596 §2.2 use the address octets in network order.
    private static DnsResourceRecord Address(DnsName owner, string text)
    {
        byte[] bytes = IPAddress.Parse(text).GetAddressBytes();
        return new(
            owner,
            bytes.Length == 4 ? DnsResourceRecordTypeEnum.A : DnsResourceRecordTypeEnum.Aaaa,
            DnsClassEnum.Internet,
            60,
            bytes
        );
    }

    private static DnsResourceRecord Cname(DnsName owner, DnsName target) =>
        new(
            owner,
            DnsResourceRecordTypeEnum.Cname,
            DnsClassEnum.Internet,
            60,
            target.ToUncompressedWireBytes()
        );

    private static async Task<DnsQueryAnsweredEvent> RunAsync(
        DnsMessage response,
        DnsResourceRecordTypeEnum type = DnsResourceRecordTypeEnum.A,
        DnsAnswerSourceEnum source = DnsAnswerSourceEnum.Forwarder,
        bool registered = true,
        DnsName match = null,
        bool datagram = false,
        int? limit = null,
        bool summary = false
    )
    {
        DnsMessage request = new() { Questions = [new(Name, type, DnsClassEnum.Internet)] };
        response.Questions.Clear();
        response.Questions.AddRange(request.Questions);
        RecordingEventPublisher events = new();
        Policy policy = new(match ?? Name, summary);
        await using DnsQueryProcessingPipeline pipeline = new(
            new FixedDispatcher(response, source),
            new StaticOptionsMonitor<DnsQueryProcessingPipelineOptions>(new()),
            NullLogger<DnsQueryProcessingPipeline>.Instance,
            eventPublisher: events,
            answerSummaryPolicy: policy,
            answerAddressPolicy: registered ? policy : null
        );
        TaskCompletionSource<byte[]> reply = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        await pipeline.StartAsync(CancellationToken.None);
        try
        {
            await pipeline.EnqueueAsync(
                new DnsInboundMessage(
                    DnsMessageWriter.Write(request),
                    datagram ? DnsTransportProtocolEnum.Udp : DnsTransportProtocolEnum.Tcp,
                    IPAddress.Loopback,
                    (bytes, _) =>
                    {
                        reply.TrySetResult(bytes.ToArray());
                        return ValueTask.CompletedTask;
                    }
                )
                {
                    MaxResponseOctets = limit,
                    OnDropped = reason =>
                    {
                        if (reason == DnsQueryDropReasonEnum.ResponseTooLarge)
                            reply.TrySetResult(null);
                        else
                            reply.TrySetException(new InvalidOperationException(reason.ToString()));
                    },
                }
            );
            byte[] bytes = await reply.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (datagram)
                Assert.True(DnsMessageReader.Read(bytes).IsTruncated);
            else if (limit.HasValue)
                Assert.Null(bytes);
            else
                Assert.NotNull(bytes);
            return Assert.Single(events.Published.OfType<DnsQueryAnsweredEvent>());
        }
        finally
        {
            await pipeline.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Returns the supplied answer regardless of the query to test pipeline safeguards.</summary>
    private sealed class FixedDispatcher(DnsMessage response, DnsAnswerSourceEnum source)
        : IDnsQueryDispatcher
    {
        /// <inheritdoc />
        public ValueTask<DnsMessage> DispatchAsync(
            DnsQueryContext context,
            CancellationToken stoppingToken = default
        )
        {
            context.Outcome.SetSource(source);
            return ValueTask.FromResult(response);
        }
    }

    /// <summary>Requests text and local addresses independently.</summary>
    private sealed record Policy(DnsName Match, bool Enabled)
        : IDnsAnswerAddressPolicy,
            IDnsAnswerSummaryPolicy
    {
        /// <inheritdoc />
        public bool ShouldCapture(DnsName name) => Match.Equals(name);
    }
}
