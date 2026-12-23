using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.ClientSubnet;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Recursive.Caching;
using Ninlil.Dns.Server.Recursive.Resolution;
using Ninlil.Dns.Server.Recursive.Tests.Fakes;
using Ninlil.Dns.Server.Recursive.Transport;

// Define our namespace.
namespace Ninlil.Dns.Server.Recursive.Tests;

/// <summary>
///     These tests hold the real iterative engine at a single fake root server so all queries
///     start before the first answer can reach the recursive cache.
/// </summary>
public sealed class RecursiveQueryResolverCoalescingTests
{
    private readonly Gate _upstream = new();
    private readonly RecursiveQueryResolver _resolver;

    /// <summary>Creates a fresh resolver with one root and no validation lookups.</summary>
    public RecursiveQueryResolverCoalescingTests()
    {
        StaticOptionsMonitor<RecursiveServerOptions> options = new(
            new()
            {
                EnableRecursion = true,
                EnableDnssecValidation = false,
                EnableQnameMinimization = false,
                RootHintServersOverride =
                [
                    new() { Name = "root.example.org", Addresses = ["192.0.2.1"] },
                ],
            }
        );
        RecursiveCache cache = new(options, new RecordingEventPublisher());
        _resolver = new(
            new IterativeResolutionEngine(cache, _upstream, options),
            new UnreachableDnssecValidator(),
            options,
            clientSubnetService: new EdnsClientSubnetService(
                new StaticOptionsMonitor<EdnsClientSubnetOptions>(new() { Enable = true })
            )
        );
    }

    /// <summary>Each request owns its response even when the upstream work is shared.</summary>
    [Fact]
    public async Task Resolve_OneHundredConcurrentMisses_SendOneUpstreamQuery()
    {
        Task<DnsQueryResolution>[] pending = Enumerable
            .Range(1, 100)
            .Select(i => Ask((ushort)i))
            .ToArray();
        _upstream.Release.SetResult();
        DnsQueryResolution[] replies = await Task.WhenAll(pending)
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, _upstream.Count);
        Assert.Equal(0, _resolver.InFlightCount);
        for (int i = 0; i < replies.Length; i++)
        {
            DnsMessage reply = replies[i].Response;
            Assert.Equal((ushort)(i + 1), reply.Id);
            Assert.Single(reply.Answers);
            Assert.Equal(i % 2 == 0, reply.Edns is null);
            Assert.Equal(
                i % 2 == 0 ? "www"u8.ToArray() : "WWW"u8.ToArray(),
                reply.Questions[0].Name.Labels[0]
            );
            reply.Answers.Clear();
        }
    }

    /// <summary>A cancelled leader ends the wait without a retry storm or a retained entry.</summary>
    [Fact]
    public async Task Resolve_CancelledLeader_ReleasesFollowersAndAllowsFreshLookup()
    {
        using CancellationTokenSource cancellation = new();
        Task<DnsQueryResolution> leader = Ask(1, stoppingToken: cancellation.Token);
        Task<DnsQueryResolution> follower = Ask(2);
        Assert.Equal(1, _resolver.InFlightCount);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            leader.WaitAsync(TimeSpan.FromSeconds(5))
        );
        Assert.Equal(
            DnsResponseCodeEnum.ServerFailure,
            (await follower.WaitAsync(TimeSpan.FromSeconds(5))).Response.ResponseCode
        );
        Assert.Equal(0, _resolver.InFlightCount);
        Assert.Equal(1, _upstream.Count);
        _upstream.Release.SetResult();
        Assert.Single((await Ask(3)).Response.Answers);
        Assert.Equal(2, _upstream.Count);
    }

    /// <summary>Cancellation also wins when a transport returns normally after cancellation.</summary>
    [Fact]
    public async Task Resolve_LeaderCancelledDuringCompletion_DoesNotPublishSuccess()
    {
        using CancellationTokenSource cancellation = new();
        _upstream.OnCompletion = cancellation.Cancel;
        Task<DnsQueryResolution> leader = Ask(1, stoppingToken: cancellation.Token);
        Task<DnsQueryResolution> follower = Ask(2);
        _upstream.Release.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            leader.WaitAsync(TimeSpan.FromSeconds(5))
        );
        Assert.Equal(
            DnsResponseCodeEnum.ServerFailure,
            (await follower.WaitAsync(TimeSpan.FromSeconds(5))).Response.ResponseCode
        );
        Assert.Equal(0, _resolver.InFlightCount);
    }

    /// <summary>Only the waiting client observes cancellation of its own token.</summary>
    [Fact]
    public async Task Resolve_CancelledFollower_LeavesLeaderAndOtherWaitersRunning()
    {
        using CancellationTokenSource cancellation = new();
        Task<DnsQueryResolution> leader = Ask(1);
        Task<DnsQueryResolution> follower = Ask(2, stoppingToken: cancellation.Token);
        Task<DnsQueryResolution> other = Ask(3);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            follower.WaitAsync(TimeSpan.FromSeconds(5))
        );
        Assert.Equal(1, _resolver.InFlightCount);
        _upstream.Release.SetResult();
        Assert.Single((await leader).Response.Answers);
        Assert.Single((await other).Response.Answers);
        Assert.Equal(1, _upstream.Count);
        Assert.Equal(0, _resolver.InFlightCount);
    }

    /// <summary>A thrown upstream error cannot strand a waiting client.</summary>
    [Fact]
    public async Task Resolve_LeaderThrows_ReturnsServerFailureToFollower()
    {
        Task<DnsQueryResolution> leader = Ask(1);
        Task<DnsQueryResolution> follower = Ask(2);
        _upstream.Release.SetException(new InvalidOperationException("Upstream failed."));
        await Assert.ThrowsAsync<InvalidOperationException>(() => leader);
        Assert.Equal(
            DnsResponseCodeEnum.ServerFailure,
            (await follower.WaitAsync(TimeSpan.FromSeconds(5))).Response.ResponseCode
        );
        Assert.Equal(1, _upstream.Count);
        Assert.Equal(0, _resolver.InFlightCount);
    }

    /// <summary>DO, CD and distinct outbound subnets separate otherwise identical questions.</summary>
    [Fact]
    public async Task Resolve_DifferentFlagsOrSubnets_UseIndependentLookups()
    {
        Task<DnsQueryResolution>[] pending =
        [
            Ask(1),
            Ask(2, dnssecOk: true),
            Ask(3, cd: true),
            Ask(4, address: "198.51.100.3"),
            Ask(5, address: "198.51.100.10"),
        ];
        Assert.Equal(4, _resolver.InFlightCount);
        _upstream.Release.SetResult();
        await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(4, _upstream.Count);
        Assert.Equal(0, _resolver.InFlightCount);
    }

    private Task<DnsQueryResolution> Ask(
        ushort id,
        bool dnssecOk = false,
        bool cd = false,
        string address = "192.0.2.3",
        CancellationToken stoppingToken = default
    ) =>
        _resolver
            .TryResolveAsync(
                new DnsQueryContext(
                    new DnsMessage
                    {
                        Id = id,
                        RecursionDesired = true,
                        CheckingDisabled = cd,
                        Edns =
                            id % 2 == 0 || dnssecOk
                                ? new DnsEdnsOptions(0, 1232, dnssecOk, [])
                                : null,
                        Questions =
                        [
                            new DnsQuestion(
                                DnsName.Parse(id % 2 == 0 ? "WWW.example.org" : "www.example.org"),
                                DnsResourceRecordTypeEnum.A,
                                DnsClassEnum.Internet
                            ),
                        ],
                    },
                    DnsTransportProtocolEnum.Udp,
                    IPAddress.Parse(address),
                    DateTimeOffset.UtcNow
                ),
                stoppingToken
            )
            .AsTask();

    /// <summary>Holds each send until the test releases it or the caller cancels it.</summary>
    private sealed class Gate : IUpstreamDnsClient
    {
        private int _count;

        /// <summary>Runs after the last cancellable wait, just before the transport returns.</summary>
        public Action OnCompletion { get; set; }

        /// <summary>Counts sends before the gate opens.</summary>
        public int Count => Volatile.Read(ref _count);

        /// <summary>Allows all outstanding sends to finish together.</summary>
        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public async Task<DnsMessage> QueryAsync(
            IPAddress serverAddress,
            DnsName name,
            DnsResourceRecordTypeEnum type,
            DnsClassEnum recordClass,
            bool dnssecOk,
            DnsEdnsOption clientSubnetOption = null,
            CancellationToken stoppingToken = default
        )
        {
            Interlocked.Increment(ref _count);
            await Release.Task.WaitAsync(stoppingToken);
            OnCompletion?.Invoke();
            return new DnsMessage
            {
                IsResponse = true,
                IsAuthoritativeAnswer = true,
                Answers =
                {
                    new DnsResourceRecord(name, type, recordClass, 60, [93, 184, 216, 34]),
                },
            };
        }
    }
}
