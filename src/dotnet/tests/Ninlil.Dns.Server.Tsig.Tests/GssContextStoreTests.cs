using System.Collections.Concurrent;
using System.Net;
using System.Security.Authentication;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Tsig.Gss;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Tests;

/// <summary>
///     Tests GSS negotiation, expiry and reply signing with disposable fake acceptors and a
///     manual clock. The tests identify a signing context by its unique one-byte MIC.
/// </summary>
public sealed class GssContextStoreTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly DnsName Key = DnsName.Parse("key.example.");
    private readonly ManualTimeProvider clock = new(Start);
    private readonly Provider provider = new();

    private GssContextStore CreateStore(int capacity) =>
        new(provider, clock, capacity, NullLogger<GssContextStore>.Instance);

    /// <summary>
    ///     Keeps the caller identity private until the last negotiation step and returns the provider
    ///     response token.
    /// </summary>
    [Fact]
    public void Step_WithContinuation_ExposesOnlyTheCompletedIdentityAndResponseToken()
    {
        using GssContextStore store = CreateStore(2);
        GssStepResult first = store.Step(Key, [0]);
        Assert.Equal(GssStepStatus.Continue, first.Status);
        Assert.Equal(new byte[] { 42 }, first.Token);
        Assert.Null(first.Lease);
        Assert.False(store.TryVerify(Key, [3], [1], out var unfinished));
        Assert.Null(unfinished);

        using GssReplyLease lease = Establish(store, Key);
        Assert.Equal("peer/1", lease.Principal);
        Assert.Equal(new byte[] { 1 }, lease.GetMic([3]));
        Assert.Equal(GssStepStatus.NameInUse, store.Step(Key, [1]).Status);
        Assert.False(store.TryVerify(Key, [3], [99], out var invalid));
        Assert.Null(invalid);
        Assert.False(store.TryVerify(Key, [3], [255], out var rejectedByProvider));
        Assert.Null(rejectedByProvider);
        Assert.True(store.TryVerify(Key, [3], [1], out var verified));
        using (verified)
            Assert.Equal("peer/1", verified.Principal);
        Assert.Single(provider.Contexts);
    }

    /// <summary>
    ///     Rejects negotiation when the provider has no lifetime left and disposes the context.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void Step_WithoutRemainingProviderLifetime_RejectsAndReleasesTheContext(int? seconds)
    {
        provider.Expiry = seconds.HasValue ? Start.AddSeconds(seconds.Value) : null;
        using GssContextStore store = CreateStore(1);
        Assert.Equal(GssStepStatus.Continue, store.Step(Key, [0]).Status);
        GssStepResult completed = store.Step(Key, [1], Start.AddHours(1));
        Assert.Equal(GssStepStatus.Rejected, completed.Status);
        Assert.Null(completed.Lease);
        Assert.Equal(1, Assert.Single(provider.Contexts).Disposals);
    }

    /// <summary>Enforces the shorter expiry even when a reply already holds a lease.</summary>
    [Theory]
    [InlineData(5, 11)]
    [InlineData(11, 5)]
    public void GetMic_AtTheEarlierExpiry_RejectsSigningEvenThroughAPinnedLease(
        int providerSeconds,
        int capSeconds
    )
    {
        provider.Expiry = Start.AddSeconds(providerSeconds);
        using GssContextStore store = CreateStore(1);
        Assert.Equal(
            GssStepStatus.Continue,
            store.Step(Key, [0], Start.AddSeconds(capSeconds)).Status
        );
        using GssReplyLease lease = Establish(store, Key);
        clock.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(new byte[] { 1 }, lease.GetMic([]));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Throws<AuthenticationException>(() => lease.GetMic([]));
        clock.Set(Start);
        Assert.Throws<AuthenticationException>(() => lease.GetMic([]));
        Assert.False(store.TryVerify(Key, [], [1], out _));
        Assert.Equal(0, Assert.Single(provider.Contexts).Disposals);
        lease.Dispose();
        Assert.Equal(1, Assert.Single(provider.Contexts).Disposals);
    }

    /// <summary>
    ///     Expires an unfinished negotiation based on its creation time even without another lookup.
    /// </summary>
    [Fact]
    public void Step_HalfOpenContextAgesFromItsCreation_ExpiresIdleWithoutAnotherLookup()
    {
        using GssContextStore store = CreateStore(1);
        Assert.Equal(GssStepStatus.Continue, store.Step(Key, [0]).Status);
        Context original = Assert.Single(provider.Contexts);
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(GssStepStatus.Continue, store.Step(Key, [0]).Status);
        Assert.Equal(0, original.Disposals);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, original.Disposals);
        using GssReplyLease replacement = Establish(store, Key);
        Assert.Equal("peer/2", replacement.Principal);
    }

    /// <summary>
    ///     Discards unfinished negotiation when it runs out of permitted steps or the provider rejects
    ///     it.
    /// </summary>
    [Fact]
    public void Step_TooManyContinuationsOrProviderRejection_DropsTheNegotiation()
    {
        using GssContextStore store = CreateStore(1);
        for (int i = 0; i < 10; i++)
            Assert.Equal(GssStepStatus.Continue, store.Step(Key, [0]).Status);
        Assert.Equal(GssStepStatus.Rejected, store.Step(Key, [1]).Status);
        Assert.Equal(1, Assert.Single(provider.Contexts).Disposals);
        Assert.Equal(GssStepStatus.Rejected, store.Step(Key, [255]).Status);
        Assert.All(provider.Contexts, c => Assert.Equal(1, c.Disposals));
    }

    /// <summary>
    ///     Keeps a pending reply tied to its original context when a key name is reused.
    /// </summary>
    [Fact]
    public void Retire_AfterNameReuse_SignsTheOriginalReplyAndLeavesTheReplacementAlone()
    {
        using GssContextStore store = CreateStore(2);
        using GssReplyLease original = Establish(store, Key);
        Assert.True(store.TryVerify(Key, [], [1], out var request));
        using (request)
        {
            Assert.True(store.Retire(request));
            Assert.False(store.TryVerify(Key, [], [1], out _));
            using GssReplyLease replacement = Establish(store, Key);
            Assert.False(store.Retire(request));
            Assert.Equal(new byte[] { 1 }, request.GetMic([]));
            Assert.Equal(new byte[] { 2 }, replacement.GetMic([]));
            Assert.Equal(GssStepStatus.Capacity, store.Step(DnsName.Root, [0]).Status);
        }
        original.Dispose();
        original.Dispose();
        Assert.Equal(1, provider.Contexts.First().Disposals);
        Assert.Throws<ObjectDisposedException>(() => original.GetMic([]));
    }

    /// <summary>
    ///     Evicts the oldest context that is not pinned when admitting a new context at capacity.
    /// </summary>
    [Fact]
    public void Step_AtCapacity_EvictsTheOldestUnpinnedContext()
    {
        using GssContextStore store = CreateStore(2);
        Establish(store, Key).Dispose();
        using GssReplyLease second = Establish(store, DnsName.Root);
        Assert.True(store.TryVerify(Key, [], [1], out var request));
        request.Dispose();
        using GssReplyLease admitted = Establish(store, DnsName.Parse("new"));
        Assert.False(store.TryVerify(Key, [], [1], out _));
        Assert.Equal(1, provider.Contexts.First().Disposals);
        Assert.Equal(GssStepStatus.Capacity, store.Step(DnsName.Parse("later"), [0]).Status);
        Assert.Equal(new byte[] { 2 }, second.GetMic([]));
    }

    /// <summary>
    ///     Protects authenticated peers from eviction by an unauthenticated admission.
    /// </summary>
    [Fact]
    public void Step_UnauthenticatedAdmission_CannotDisplaceAnAuthenticatedPeer()
    {
        using GssContextStore store = CreateStore(1);
        Establish(store, Key).Dispose();

        Assert.Equal(GssStepStatus.Rejected, store.Step(DnsName.Root, [255]).Status);
        Assert.Equal(GssStepStatus.Capacity, store.Step(DnsName.Root, [0]).Status);
        Assert.True(store.TryVerify(Key, [], [1], out GssReplyLease reply));
        reply.Dispose();
        Assert.All(provider.Contexts.Skip(1), context => Assert.Equal(1, context.Disposals));
        using GssReplyLease replacement = Establish(store, DnsName.Root);
        Assert.False(store.TryVerify(Key, [], [1], out _));
    }

    /// <summary>
    ///     Abandons only the exact step that issued the handle even after the peer retries.
    /// </summary>
    [Fact]
    public void Abandon_AfterRetry_OnlyRemovesTheExactNegotiationStep()
    {
        using GssContextStore store = CreateStore(1);
        GssStepResult first = store.Step(Key, [0]);
        GssStepResult second = store.Step(Key, [0]);
        first.Abandon();
        Assert.Equal(0, Assert.Single(provider.Contexts).Disposals);
        second.Abandon();
        Assert.Equal(1, Assert.Single(provider.Contexts).Disposals);

        GssStepResult final = store.Step(Key, [1]);
        final.Abandon();
        final.Lease.Dispose();
        using GssReplyLease retry = Establish(store, Key);
        final.Abandon();
        Assert.True(store.TryVerify(Key, [], [3], out GssReplyLease verified));
        verified.Dispose();
    }

    /// <summary>
    ///     Uses case-insensitive private names without treating different label boundaries as equal.
    /// </summary>
    [Fact]
    public void Step_UsesPrivateCaseInsensitiveLabels_PreservesLabelBoundaries()
    {
        using GssContextStore store = CreateStore(2);
        byte[] label = [(byte)'A', (byte)'.', (byte)'B'];
        DnsName name = new([label]);
        Establish(store, name).Dispose();
        label[0] = (byte)'X';
        Assert.True(store.TryVerify(DnsName.Parse(@"a\.b"), [], [1], out var verified));
        verified.Dispose();
        Assert.False(store.TryVerify(DnsName.Parse("a.b"), [], [1], out _));
        using GssReplyLease distinct = Establish(store, DnsName.Parse("a.b"));
        Assert.Equal("peer/2", distinct.Principal);
    }

    /// <summary>
    ///     Serializes verification for each peer while permitting independent peers to advance.
    /// </summary>
    [Fact]
    public async Task TryVerify_ConcurrentOperations_SerializesOnePeerAndAllowsOthersToProgress()
    {
        using GssContextStore store = CreateStore(2);
        Establish(store, Key).Dispose();
        Context context = Assert.Single(provider.Contexts);
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim proceed = new();
        context.Verifying = () =>
        {
            entered.Set();
            Assert.True(proceed.Wait(TimeSpan.FromSeconds(10)));
        };
        Task verify = Task.Run(() =>
        {
            Assert.True(store.TryVerify(Key, [], [1], out var lease));
            lease.Dispose();
        });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Task sameKey = Task.Run(() =>
            {
                Assert.True(store.TryVerify(Key, [], [1], out var lease));
                lease.Dispose();
            });
            using GssReplyLease other = await Task.Run(() => Establish(store, DnsName.Root))
                .WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal("peer/2", other.Principal);
            proceed.Set();
            await Task.WhenAll(verify, sameKey);
            Assert.Equal(1, context.MaximumVerifiers);
        }
        finally
        {
            proceed.Set();
            await verify;
        }
    }

    /// <summary>One provider failure must not escape the cleanup timer or strand other expired handles.</summary>
    [Fact]
    public void Sweep_WhenOneProviderFailsToDispose_ReleasesTheRestAndRestoresCapacity()
    {
        using GssContextStore store = CreateStore(2);
        Assert.Equal(GssStepStatus.Continue, store.Step(Key, [0]).Status);
        Assert.Equal(GssStepStatus.Continue, store.Step(DnsName.Root, [0]).Status);
        provider.Contexts.First().FailDisposal = true;

        clock.Advance(TimeSpan.FromSeconds(60));

        Assert.All(provider.Contexts, context => Assert.Equal(1, context.Disposals));
        using GssReplyLease first = Establish(store, Key);
        using GssReplyLease second = Establish(store, DnsName.Root);
    }

    /// <summary>
    ///     Stops signing at store disposal and releases each context once even if a reply remains
    ///     outstanding.
    /// </summary>
    [Fact]
    public void Dispose_WithAnOutstandingReply_StopsSigningAndReleasesEachContextOnce()
    {
        using GssContextStore store = CreateStore(2);
        using GssReplyLease lease = Establish(store, Key);
        Assert.Equal(GssStepStatus.Continue, store.Step(DnsName.Root, [0]).Status);
        store.Dispose();
        store.Dispose();
        Assert.Throws<ObjectDisposedException>(() => lease.GetMic([]));
        lease.Dispose();
        Assert.All(provider.Contexts, c => Assert.Equal(1, c.Disposals));
    }

    /// <summary>
    ///     Retires a context after the provider fails to sign so other callers cannot reuse it.
    /// </summary>
    [Fact]
    public void GetMic_ProviderCannotSign_RetiresTheContextForAllCallers()
    {
        using GssContextStore store = CreateStore(2);
        using GssReplyLease lease = Establish(store, Key);
        Context context = Assert.Single(provider.Contexts);
        context.FailSigning = true;
        Assert.Throws<AuthenticationException>(() => lease.GetMic([]));
        context.FailSigning = false;
        Assert.Throws<AuthenticationException>(() => lease.GetMic([]));
        Assert.False(store.TryVerify(Key, [], [1], out _));
        Assert.Equal(0, context.Disposals);
        lease.Dispose();
        Assert.Equal(1, context.Disposals);
    }

    /// <summary>Allows one timely retry with the same peer and token.</summary>
    [Fact]
    public void Retry_OnlySamePeerAndToken_CanRecoverOnceWithinTheDeadline()
    {
        using GssContextStore store = CreateStore(2);
        GssStepResult first = store.Step(Key, [1]);
        first.RetainForTcp(IPAddress.Loopback);
        first.Lease.Dispose();
        Assert.False(store.TryVerify(Key, [], [1], out _));
        Assert.Equal(
            GssStepStatus.NameInUse,
            store.Step(Key, [1], tcpPeer: IPAddress.IPv6Loopback).Status
        );
        Assert.Equal(
            GssStepStatus.NameInUse,
            store.Step(Key, [0], tcpPeer: IPAddress.Loopback).Status
        );
        Assert.Equal(GssStepStatus.NameInUse, store.Step(Key, [1]).Status);
        using GssReplyLease recovered = store.Step(Key, [1], tcpPeer: IPAddress.Loopback).Lease;
        Assert.Equal("peer/1", recovered.Principal);
        Assert.Equal(
            GssStepStatus.NameInUse,
            store.Step(Key, [1], tcpPeer: IPAddress.Loopback).Status
        );
        GssStepResult other = store.Step(DnsName.Root, [1]);
        other.RetainForTcp(IPAddress.Loopback);
        other.Lease.Dispose();
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(1, provider.Contexts.Last().Disposals);
        Assert.Equal(0, provider.Contexts.First().Disposals);
    }

    private static GssReplyLease Establish(GssContextStore store, DnsName name)
    {
        GssStepResult result = store.Step(name, [1]);
        Assert.Equal(GssStepStatus.Established, result.Status);
        Assert.Equal(new byte[] { 43 }, result.Token);
        return Assert.IsAssignableFrom<GssReplyLease>(result.Lease);
    }

    /// <summary>Issues individually identifiable acceptors with a configurable provider lifetime.</summary>
    private sealed class Provider : IGssSecurityContextFactory
    {
        private int sequence;

        /// <summary>Records every provider context the factory creates.</summary>
        public ConcurrentQueue<Context> Contexts { get; } = new();

        /// <summary>Sets the provider expiry for newly issued contexts.</summary>
        public DateTimeOffset? Expiry { get; set; } = Start.AddHours(1);

        /// <summary>
        ///     Issues a context with a unique fixture byte and the configured expiry.
        /// </summary>
        public IGssSecurityContext Create()
        {
            Context context = new((byte)Interlocked.Increment(ref sequence), Expiry);
            Contexts.Enqueue(context);
            return context;
        }
    }

    /// <summary>Simulates native state and records concurrent provider use and disposal.</summary>
    private sealed class Context(byte id, DateTimeOffset? expiry) : IGssSecurityContext
    {
        private int verifying;

        /// <summary>Indicates whether the fixture has received its completion token.</summary>
        public bool IsComplete { get; private set; }

        /// <summary>Exposes the fixture principal only after negotiation completes.</summary>
        public string RemotePrincipal => IsComplete ? $"peer/{id}" : null;

        /// <summary>Reports the provider deadline set at context creation.</summary>
        public DateTimeOffset? ExpiresAtUtc => expiry;

        /// <summary>Counts disposal calls to detect repeat cleanup.</summary>
        public int Disposals { get; private set; }

        /// <summary>Records peak concurrent verification calls on this provider context.</summary>
        public int MaximumVerifiers { get; private set; }

        /// <summary>
        ///     Allows the test to block or observe verification while a provider operation is in
        ///     progress.
        /// </summary>
        public Action Verifying { get; set; }

        /// <summary>
        ///     Accepts the fixture completion token, returns a continuation token, or throws for the
        ///     rejection token.
        /// </summary>
        public bool Step(byte[] token, out byte[] outToken)
        {
            if (token[0] == 255)
                throw new AuthenticationException();
            IsComplete = token[0] == 1;
            outToken = [IsComplete ? (byte)43 : (byte)42];
            return IsComplete;
        }

        /// <summary>Makes the provider throw when asked to sign.</summary>
        public bool FailSigning { get; set; }

        /// <summary>
        ///     Returns the context identifier as its fixture MIC unless signing is set to fail.
        /// </summary>
        public byte[] GetMic(ReadOnlySpan<byte> message) =>
            FailSigning ? throw new AuthenticationException() : [id];

        /// <summary>
        ///     Tracks parallel calls and verifies that the supplied MIC matches this context.
        /// </summary>
        public bool VerifyMic(ReadOnlySpan<byte> message, ReadOnlySpan<byte> mic)
        {
            int active = Interlocked.Increment(ref verifying);
            try
            {
                MaximumVerifiers = Math.Max(active, MaximumVerifiers);
                Verifying?.Invoke();
                if (mic.Length == 1 && mic[0] == 255)
                    throw new AuthenticationException("The security provider rejected the MIC.");
                return mic.Length == 1 && mic[0] == id;
            }
            finally
            {
                Interlocked.Decrement(ref verifying);
            }
        }

        /// <summary>Makes the provider throw after recording a disposal call.</summary>
        public bool FailDisposal { get; set; }

        /// <summary>
        ///     Counts context releases and can throw to simulate a native cleanup failure.
        /// </summary>
        public void Dispose()
        {
            Disposals++;
            if (FailDisposal)
                throw new InvalidOperationException("The provider failed to release its context.");
        }
    }
}
