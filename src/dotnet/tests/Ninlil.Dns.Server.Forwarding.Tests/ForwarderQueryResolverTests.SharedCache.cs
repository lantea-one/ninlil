using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Forwarding.Caching;
using Ninlil.Dns.Server.Forwarding.Tests.Fakes;
using Ninlil.Dns.Server.Recursive;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Tests;

/// <summary>Exercises two independent forwarder caches with a counting loopback upstream.</summary>
public sealed partial class ForwarderQueryResolverTests
{
    private ForwardedResponseCache CreateSharedCache(IForwardedResponseSharedStore store) =>
        new(
            new StaticOptionsMonitor<ForwardingOptions>(_cachingForwardingOptions),
            new StaticOptionsMonitor<RecursiveServerOptions>(_cachingRecursiveOptions),
            new RecordingEventPublisher(),
            _cacheClock,
            store
        );

    /// <summary>
    ///     Checks that a peer hit retains the age of the original answer while using the requesting
    ///     client's ID and cache attribution.
    /// </summary>
    [Fact]
    public async Task SharedCache_SecondResolver_ReturnsTheFirstResolversAnswerWithItsOriginalAge()
    {
        using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Loopback)
        );
        await SeedForwarderAsync($"127.0.0.1:{upstream.Port}");
        MemorySharedStore store = new();
        var first = CreateCachingResolver(CreateSharedCache(store));
        var second = CreateCachingResolver(CreateSharedCache(store));
        await first.TryResolveAsync(BuildContext(BuildQuery(1, "example.com")));
        _cacheClock.Advance(TimeSpan.FromSeconds(15));
        DnsQueryContext peerQuery = BuildContext(BuildQuery(2, "EXAMPLE.com"));
        var result = await second.TryResolveAsync(peerQuery);
        Assert.Equal(1, upstream.QueryCount);
        Assert.Equal(285u, FirstAnswerTtl(result));
        Assert.Equal(2, result.Response.Id);
        Assert.Equal(DnsAnswerSourceEnum.Cache, peerQuery.Outcome.AnswerSource);
        Assert.Null(peerQuery.Outcome.Upstream);
        store.Failure = new IOException();
        _cacheClock.Advance(TimeSpan.FromSeconds(15));
        var local = await second.TryResolveAsync(BuildContext(BuildQuery(3, "example.com")));
        Assert.Equal(270u, FirstAnswerTtl(local));
        Assert.Equal(1, upstream.QueryCount);
    }

    /// <summary>
    ///     Checks that a shared response with another question is a miss and causes a fresh
    ///     upstream request.
    /// </summary>
    [Fact]
    public async Task SharedCache_ValueForADifferentQuestion_QueriesUpstream()
    {
        using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Loopback)
        );
        await SeedForwarderAsync($"127.0.0.1:{upstream.Port}");
        MemorySharedStore store = new();
        var first = CreateCachingResolver(CreateSharedCache(store));
        var second = CreateCachingResolver(CreateSharedCache(store));
        await first.TryResolveAsync(BuildContext(BuildQuery(1, "example.com")));
        Assert.NotNull(store.Value);
        await second.TryResolveAsync(BuildContext(BuildQuery(2, "other.example")));
        Assert.Equal(2, upstream.QueryCount);
    }

    /// <summary>
    ///     Checks that a shared store failure leaves the upstream and local cache path usable.
    /// </summary>
    [Fact]
    public async Task SharedCache_WhenUnavailable_UsesTheUpstreamAndLocalCache()
    {
        using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Loopback)
        );
        await SeedForwarderAsync($"127.0.0.1:{upstream.Port}");
        MemorySharedStore store = new() { Failure = new IOException() };
        var resolver = CreateCachingResolver(CreateSharedCache(store));
        await resolver.TryResolveAsync(BuildContext(BuildQuery(1, "example.com")));
        await resolver.TryResolveAsync(BuildContext(BuildQuery(2, "example.com")));
        Assert.Equal(1, upstream.QueryCount);
        Assert.Equal(1, store.Reads);
    }

    /// <summary>
    ///     Checks that local eviction cannot be undone by importing the same old response from a
    ///     peer.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedCache_AfterLocalRemoval_DoesNotResurrectTheOldAnswer(bool flush)
    {
        using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Loopback)
        );
        await SeedForwarderAsync($"127.0.0.1:{upstream.Port}");
        MemorySharedStore store = new();
        var first = CreateCachingResolver(CreateSharedCache(store));
        var cache = CreateSharedCache(store);
        var second = CreateCachingResolver(cache);
        await first.TryResolveAsync(BuildContext(BuildQuery(1, "example.com")));
        await second.TryResolveAsync(BuildContext(BuildQuery(2, "example.com")));
        Assert.Equal(1, upstream.QueryCount);
        _cacheClock.Advance(TimeSpan.FromSeconds(1));
        if (flush)
            cache.Flush();
        else
            cache.Remove(DnsName.Parse("example.com"));
        await second.TryResolveAsync(BuildContext(BuildQuery(3, "example.com")));
        Assert.Equal(2, upstream.QueryCount);
    }

    /// <summary>
    ///     Checks that an unresponsive shared store cannot delay resolution indefinitely or prevent
    ///     the upstream path.
    /// </summary>
    [Fact]
    public async Task SharedCache_AnUnresponsiveStore_CannotHoldTheUpstreamQuery()
    {
        using FakeUdpUpstream upstream = FakeUdpUpstream.Start(
            BuildPositiveResponse(IPAddress.Loopback)
        );
        await SeedForwarderAsync($"127.0.0.1:{upstream.Port}");
        var never = new TaskCompletionSource<byte[]>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        MemorySharedStore store = new() { PendingRead = never.Task };
        var resolver = CreateCachingResolver(CreateSharedCache(store));
        var resolution = await resolver
            .TryResolveAsync(BuildContext(BuildQuery(7, "example.com")))
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(resolution.IsHandled);
        Assert.Equal(1, store.Reads);
        Assert.Equal(1, upstream.QueryCount);
        never.SetResult(null);
    }

    /// <summary>
    ///     Checks that stalled store reads and writes share an outstanding-command bound and
    ///     recovery leaves both cache paths usable.
    /// </summary>
    [Fact]
    public async Task SharedCache_WhenTimedOutCommandsAreStillPending_BoundsReadsAndWritesTogether()
    {
        var response = DnsMessageReader.Read(BuildPositiveResponse(IPAddress.Loopback));
        var request = BuildQuery(1, "example.com");
        response.Questions.AddRange(request.Questions);
        var key = ForwardedResponseCacheKey.Create(request, request, ["127.0.0.1"], false);
        var pending = new TaskCompletionSource<byte[]>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        MemorySharedStore store = new() { PendingRead = pending.Task, PendingWrite = pending.Task };
        var cache = CreateSharedCache(store);
        try
        {
            List<Task> callers = [];
            for (int i = 0; i < ForwardedResponseCache.MaximumPendingSharedOperations; i++)
            {
                callers.Add(cache.TryGetSharedAsync(key, request, CancellationToken.None).AsTask());
                callers.Add(
                    cache.StoreAsync(key, response, false, CancellationToken.None).AsTask()
                );
            }
            await Task.WhenAll(callers).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(pending.Task.IsCompleted);
            Assert.True(store.Reads > 0);
            Assert.True(store.Writes > 0);
            Assert.Equal(
                ForwardedResponseCache.MaximumPendingSharedOperations,
                store.Reads + store.Writes
            );

            // Both extra requests finish synchronously without submitting or queueing another command.
            Assert.True(
                cache
                    .TryGetSharedAsync(key, request, CancellationToken.None)
                    .IsCompletedSuccessfully
            );
            Assert.True(
                cache
                    .StoreAsync(key, response, false, CancellationToken.None)
                    .IsCompletedSuccessfully
            );
            Assert.Equal(
                ForwardedResponseCache.MaximumPendingSharedOperations,
                store.Reads + store.Writes
            );
            Assert.NotNull(cache.TryGet(key, request));
        }
        finally
        {
            pending.SetException(new IOException("The pending Valkey command failed."));
        }

        store.PendingRead = null;
        store.PendingWrite = null;
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(3));
        while (store.Reads + store.Writes == ForwardedResponseCache.MaximumPendingSharedOperations)
        {
            await cache.StoreAsync(key, response, false, deadline.Token);
            await Task.Delay(1, deadline.Token);
        }
        Assert.NotNull(await cache.TryGetSharedAsync(key, request, deadline.Token));
    }

    /// <summary>
    ///     Checks that an already expired peer response cannot seed a new resolver's stale cache.
    /// </summary>
    [Fact]
    public async Task SharedCache_ExpiredPeerAnswers_CannotSupplyAStaleResponseOnANewResolver()
    {
        _cachingRecursiveOptions.EnableServeStale = true;
        _cachingForwardingOptions.PerForwarderTimeout = TimeSpan.FromMilliseconds(250);
        MemorySharedStore store = new();
        var first = CreateCachingResolver(CreateSharedCache(store));
        var second = CreateCachingResolver(CreateSharedCache(store));
        using (
            FakeUdpUpstream upstream = FakeUdpUpstream.Start(
                BuildPositiveResponse(IPAddress.Loopback)
            )
        )
        {
            await SeedForwarderAsync($"127.0.0.1:{upstream.Port}");
            await first.TryResolveAsync(BuildContext(BuildQuery(1, "example.com")));
            Assert.NotNull(store.Value);
        }

        _cacheClock.Advance(TimeSpan.FromMinutes(6));
        Assert.False(
            (await second.TryResolveAsync(BuildContext(BuildQuery(2, "example.com")))).IsHandled
        );
        Assert.True(
            (await first.TryResolveAsync(BuildContext(BuildQuery(3, "example.com")))).IsHandled
        );
    }

    /// <summary>
    ///     Checks that peer-imported answers retain their authentication result only until their
    ///     original expiry.
    /// </summary>
    [Fact]
    public async Task SharedCache_SecurePeerAnswer_UsesTheValidationResultAndHonorsTheOriginalExpiry()
    {
        MemorySharedStore store = new();
        var first = CreateSharedCache(store);
        DnsMessage request = BuildQuery(1, "example.com");
        request.AuthenticData = true;
        DnsMessage message = DnsMessageReader.Read(BuildPositiveResponse(IPAddress.Loopback));
        message.Questions.AddRange(request.Questions);
        var key = ForwardedResponseCacheKey.Create(request, request, ["127.0.0.1"], true) with
        {
            ValidationPolicy = "root-a",
        };
        await first.StoreAsync(key, message, true, CancellationToken.None);
        var second = CreateSharedCache(store);
        DnsMessage response = await second.TryGetSharedAsync(key, request, CancellationToken.None);
        Assert.NotNull(response);
        Assert.True(response.AuthenticData);
        _cacheClock.Advance(TimeSpan.FromSeconds(300));
        Assert.Null(
            await CreateSharedCache(store).TryGetSharedAsync(key, request, CancellationToken.None)
        );
    }

    /// <summary>
    ///     Checks that validation-policy changes during a query prevent its response from entering
    ///     either cache.
    /// </summary>
    [Fact]
    public async Task SharedCache_WhenValidationPolicyChangesDuringAnUpstreamQuery_DiscardsItsCacheEntry()
    {
        DnssecEnvironment environment = new();
        environment.SetInsecureDomains();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GatedUpstreamClient upstream = new(
            async (_, query, stoppingToken) =>
            {
                await release.Task.WaitAsync(stoppingToken);
                return Reply(query);
            }
        );
        await SeedForwarderAsync("192.0.2.53");
        _cachingForwardingOptions.PerForwarderTimeout = _coalescingTimeout * 2;
        MemorySharedStore store = new();
        var cache = CreateSharedCache(store);
        var resolver = CreateResolver(
            forwardingOptions: _cachingForwardingOptions,
            validator: environment.Validator,
            responseCache: cache,
            forwarderClients: [upstream],
            recursiveMonitor: environment.Monitor,
            insecureDomains: environment.InsecureDomains
        );
        var pending = StartQuery(resolver, BuildClientQuery("example.com", authenticData: true));
        try
        {
            await UntilAsync(() => upstream.CallCount == 1, "the upstream query");
            environment.SetInsecureDomains("example.com");
        }
        finally
        {
            release.TrySetResult();
        }

        var result = await pending.WaitAsync(_coalescingTimeout);
        Assert.True(result.IsHandled);
        Assert.False(result.Response.AuthenticData);
        Assert.Equal(0, store.Writes);
        Assert.Equal(0, cache.GetStatistics().EntryCount);
    }

    /// <summary>
    ///     Checks that changes to validation context, flags, or forwarding view produce a distinct
    ///     shared-cache key digest.
    /// </summary>
    [Fact]
    public void SharedCache_KeyDigest_SeparatesTrustAnchorsFlagsAndForwardingViews()
    {
        var request = BuildQuery(1, "example.com");
        var key = ForwardedResponseCacheKey.Create(request, request, ["udp://127.0.0.1"], true) with
        {
            ValidationPolicy = "root-a",
        };
        string digest = ValkeyForwardedResponseStore.Digest(key);
        Assert.Equal(
            digest,
            ValkeyForwardedResponseStore.Digest(key with { Name = DnsName.Parse("EXAMPLE.com") })
        );
        foreach (
            var other in new[]
            {
                key with
                {
                    ValidationPolicy = "root-b",
                },
                key with
                {
                    DnssecOk = !key.DnssecOk,
                },
                key with
                {
                    CheckingDisabled = !key.CheckingDisabled,
                },
                key with
                {
                    Validated = false,
                },
                key with
                {
                    RecursionDesired = !key.RecursionDesired,
                },
                key with
                {
                    HasEdns = !key.HasEdns,
                },
                key with
                {
                    Class = DnsClassEnum.Chaos,
                },
                key with
                {
                    Type = DnsResourceRecordTypeEnum.Aaaa,
                },
                key with
                {
                    ClientSubnet = "01",
                },
                key with
                {
                    UpstreamSet = "udp://127.0.0.2",
                },
            }
        )
            Assert.NotEqual(digest, ValkeyForwardedResponseStore.Digest(other));
    }

    /// <summary>Returns the last encoded value even under a different key so each receiver has to check the question.</summary>
    private sealed class MemorySharedStore : IForwardedResponseSharedStore
    {
        /// <summary>Holds a read open to exercise the deadline.</summary>
        public Task<byte[]> PendingRead { get; set; }

        /// <summary>Holds a write open to exercise the concurrency bound.</summary>
        public Task PendingWrite { get; set; }

        /// <summary>Counts writes submitted to the shared store.</summary>
        public int Writes { get; private set; }

        /// <summary>Expiry submitted alongside the shared value.</summary>
        public TimeSpan Lifetime { get; private set; }

        /// <summary>The last byte sequence written by a resolver.</summary>
        public byte[] Value { get; private set; }

        /// <summary>An optional read or write failure.</summary>
        public Exception Failure { get; set; }

        /// <summary>The number of calls that reached the shared store.</summary>
        public int Reads { get; private set; }

        /// <inheritdoc />
        public Task<byte[]> GetAsync(ForwardedResponseCacheKey key)
        {
            Reads++;
            return Failure is null
                ? PendingRead ?? Task.FromResult(Value)
                : Task.FromException<byte[]>(Failure);
        }

        /// <inheritdoc />
        public Task SetAsync(ForwardedResponseCacheKey key, byte[] value, TimeSpan lifetime)
        {
            Writes++;
            Lifetime = lifetime;
            if (Failure is not null)
                return Task.FromException(Failure);
            Value = value;
            return PendingWrite ?? Task.CompletedTask;
        }
    }

    /// <summary>The shared value and Valkey expiration both use the writer's lifetime.</summary>
    [Theory]
    [InlineData(600, 0, 600)]
    [InlineData(0, 90, 90)]
    public async Task SharedCache_WithLifetimeBounds_PreservesExpiryAcrossPeerReads(
        int minimum,
        int maximum,
        int expected
    )
    {
        MemorySharedStore store = new();
        _cachingForwardingOptions.MinimumCacheTimeToLive = TimeSpan.FromSeconds(minimum);
        _cachingForwardingOptions.MaximumCacheTimeToLive = TimeSpan.FromSeconds(maximum);
        DnsMessage request = BuildQuery(1, "example.com");
        DnsMessage answer = DnsMessageReader.Read(BuildPositiveResponse(IPAddress.Loopback));
        answer.Questions.AddRange(request.Questions);
        var key = ForwardedResponseCacheKey.Create(request, request, ["127.0.0.1"], false);
        await CreateSharedCache(store).StoreAsync(key, answer, false, CancellationToken.None);
        Assert.Equal(TimeSpan.FromSeconds(expected), store.Lifetime);
        Assert.Equal(300u, Assert.Single(answer.Answers).TimeToLive);
        _cachingForwardingOptions.MinimumCacheTimeToLive = TimeSpan.Zero;
        _cachingForwardingOptions.MaximumCacheTimeToLive = TimeSpan.Zero;
        _cacheClock.Advance(TimeSpan.FromSeconds(expected - 1));
        var peer = CreateSharedCache(store);
        DnsMessage hit = await peer.TryGetSharedAsync(key, request, CancellationToken.None);
        Assert.Equal(1u, Assert.Single(hit.Answers).TimeToLive);
        _cacheClock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(peer.TryGet(key, request));
        Assert.Null(await peer.TryGetSharedAsync(key, request, CancellationToken.None));
        Assert.Equal(1, store.Writes);
    }
}
