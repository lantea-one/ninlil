using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Tsig.Gss;

/// <summary>Identifies the outcome of accepting one token for a named GSS context.</summary>
internal enum GssStepStatus
{
    Rejected,
    Continue,
    Established,
    NameInUse,
    Capacity,
}

/// <summary>Supplies the TKEY response token and the signing lease for a completed negotiation.</summary>
internal readonly record struct GssStepResult(
    GssStepStatus Status,
    byte[] Token = null,
    GssReplyLease Lease = null,
    Action Abandon = null,
    Action<IPAddress> RetainForTcp = null
);

/// <summary>Pins the authenticated context used by a request until its caller finishes signing its reply.</summary>
internal abstract class GssReplyLease : IDisposable
{
    /// <summary>Gets the peer authenticated by this context.</summary>
    public abstract string Principal { get; }

    /// <summary>Computes a MIC for a reply while this context is valid.</summary>
    public abstract byte[] GetMic(ReadOnlySpan<byte> message);

    /// <summary>Releases the caller's reference to the context.</summary>
    public abstract void Dispose();
}

/// <summary>
///     Holds the acceptors for named GSS negotiations. A successful request receives a lease
///     on its acceptor so its reply can finish even if the client deletes or reuses the name.
/// </summary>
internal sealed class GssContextStore : IDisposable
{
    private static readonly TimeSpan NegotiationTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(1);
    private readonly IGssSecurityContextFactory factory;
    private readonly TimeProvider clock;
    private readonly int capacity;
    private readonly ILogger<GssContextStore> logger;
    private readonly ITimer timer;

    // The map lock guards admission, expiry, list membership and pins. Each entry has a
    // separate lock for provider operations. Never wait for a provider while holding the map lock.
    private readonly object gate = new();
    private readonly Dictionary<DnsName, Entry> entries = [];
    private readonly LinkedList<Entry> oldestFirst = [];
    private int occupied;
    private bool disposed;

    /// <summary>Starts a bounded store and schedules cleanup for clients that abandon negotiation.</summary>
    public GssContextStore(
        IGssSecurityContextFactory factory,
        TimeProvider clock,
        int capacity,
        ILogger<GssContextStore> logger
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        this.factory = factory;
        this.clock = clock;
        this.capacity = capacity;
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        timer = clock.CreateTimer(_ => Sweep(), null, SweepInterval, SweepInterval);
    }

    /// <summary>
    ///     Accepts one token. The optional server-imposed deadline can shorten a context's life.
    ///     RFC 3645 §4.2 places the final upper bound at the underlying mechanism's lifetime.
    /// </summary>
    public GssStepResult Step(
        DnsName key,
        byte[] token,
        DateTimeOffset? expiryCap = null,
        IPAddress tcpPeer = null
    )
    {
        ArgumentNullException.ThrowIfNull(token);
        if (expiryCap <= clock.GetUtcNow())
            return new(GssStepStatus.Rejected);

        Entry entry = Acquire(key, create: true);
        if (entry is null)
            return new(GssStepStatus.Capacity);

        Entry replaced = null;
        bool leased = false;
        try
        {
            lock (entry)
            {
                lock (gate)
                {
                    if (disposed || Expired(entry) || (!entry.Candidate && entry.Node is null))
                        return new(GssStepStatus.Rejected);
                    if (entry.Retry is { } retry)
                    {
                        // The Kerberos replay cache outlives the native acceptor. Reuse the exact
                        // accepted step once, only after TC, without offering its token to GSS again.
                        if (
                            !retry.Peer.Equals(tcpPeer)
                            || !CryptographicOperations.FixedTimeEquals(
                                retry.Digest,
                                SHA256.HashData(token)
                            )
                        )
                            return new(GssStepStatus.NameInUse);
                        entry.Retry = null;
                        int retainedStep = entry.Steps;
                        leased = entry.Established;
                        return new(
                            leased ? GssStepStatus.Established : GssStepStatus.Continue,
                            retry.Output,
                            leased ? new Lease(this, entry) : null,
                            () => Abandon(entry, retainedStep)
                        );
                    }
                    // RFC 3645 §4.1.1 preserves the established mapping on a name collision.
                    if (entry.Established)
                        return new(GssStepStatus.NameInUse);
                    if (expiryCap.HasValue && (!entry.Expiry.HasValue || expiryCap < entry.Expiry))
                        entry.Expiry = expiryCap;
                }

                // RFC 3645 §4.1.3 bounds repeated negotiation to protect the acceptor.
                if (++entry.Steps > 10)
                    return Reject(entry);

                try
                {
                    entry.Context ??= factory.Create();
                    bool complete = entry.Context.Step(token, out byte[] output);
                    string principal = complete ? entry.Context.RemotePrincipal : null;
                    DateTimeOffset? providerExpiry = complete ? entry.Context.ExpiresAtUtc : null;
                    if (
                        complete
                        && (
                            !entry.Context.IsComplete
                            || string.IsNullOrWhiteSpace(principal)
                            || providerExpiry is null
                        )
                    )
                        return Reject(entry);

                    lock (gate)
                    {
                        if (disposed || Expired(entry) || (!entry.Candidate && entry.Node is null))
                            return Reject(entry);
                        if (entry.Candidate && !complete)
                            return new(GssStepStatus.Capacity);
                        int step = entry.Steps;
                        void Retain(IPAddress peer)
                        {
                            RetryState retry = new(
                                peer,
                                SHA256.HashData(token),
                                output,
                                clock.GetTimestamp()
                            );
                            lock (entry)
                                lock (gate)
                                    if (entry.Steps == step && Available(entry))
                                        entry.Retry = retry;
                        }

                        if (!complete)
                            return new(
                                GssStepStatus.Continue,
                                output,
                                Abandon: () => Abandon(entry, step),
                                RetainForTcp: Retain
                            );

                        if (!entry.Expiry.HasValue || providerExpiry < entry.Expiry)
                            entry.Expiry = providerExpiry;
                        if (Expired(entry))
                            return Reject(entry);
                        if (entry.Candidate)
                        {
                            // Recheck under the lock because the provider ran without holding it.
                            if (entries.ContainsKey(entry.Key))
                                return new(GssStepStatus.NameInUse);
                            if (occupied > capacity)
                            {
                                Entry oldest = oldestFirst.First?.Value;
                                if (oldest is null || oldest.Pins != 0)
                                    return new(GssStepStatus.Capacity);
                                replaced = Detach(oldest);
                            }
                            Publish(entry);
                        }
                        entry.Established = true;
                        entry.Principal = principal;
                        leased = true;
                        return new(
                            GssStepStatus.Established,
                            output,
                            new Lease(this, entry),
                            () => Abandon(entry, step),
                            Retain
                        );
                    }
                }
                catch (AuthenticationException)
                {
                    return Reject(entry);
                }
                catch
                {
                    Reject(entry);
                    throw;
                }
            }
        }
        finally
        {
            if (!leased)
                Release(entry);
            if (replaced is not null)
                Destroy(replaced);
        }
    }

    /// <summary>Verifies a request MIC and pins its authenticated acceptor for the response.</summary>
    public bool TryVerify(
        DnsName key,
        ReadOnlySpan<byte> message,
        ReadOnlySpan<byte> mic,
        out GssReplyLease lease
    )
    {
        lease = null;
        Entry entry = Acquire(key, create: false);
        if (entry is null)
            return false;

        try
        {
            lock (entry)
            {
                lock (gate)
                    if (!entry.Established || entry.Retry is not null || !Available(entry))
                        return false;
                try
                {
                    if (!entry.Context.VerifyMic(message, mic))
                        return false;
                }
                catch (AuthenticationException)
                {
                    return false;
                }
                lock (gate)
                {
                    if (!Available(entry))
                        return false;
                    lease = new Lease(this, entry);
                    return true;
                }
            }
        }
        finally
        {
            if (lease is null)
                Release(entry);
        }
    }

    /// <summary>Deletes the mapping authenticated by this lease while preserving outstanding replies.</summary>
    public bool Retire(GssReplyLease lease)
    {
        if (lease is not Lease own || own.Store != this)
            return false;
        lock (gate)
        {
            if (own.Released || !Available(own.Entry))
                return false;
            Detach(own.Entry);
            return true;
        }
    }

    /// <summary>Closes admission and releases native contexts once their final operation or lease ends.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
        }
        timer.Dispose();
        Sweep();
    }

    private Entry Acquire(DnsName key, bool create)
    {
        while (true)
        {
            Entry victim;
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (entries.TryGetValue(key, out Entry found))
                {
                    if (!Expired(found))
                    {
                        found.Pins++;
                        return found;
                    }
                    victim = Detach(found);
                }
                else if (!create)
                    return null;
                else if (occupied < capacity)
                    return Reserve(key, candidate: false);
                else
                {
                    // Never let an invalid token evict a live peer. At the limit, allow just one
                    // in-flight authentication outside the map. Only a completed exchange can
                    // replace an established entry. A half-open entry can be evicted directly.
                    Entry oldest = oldestFirst.First?.Value;
                    if (occupied > capacity || oldest is null || oldest.Pins != 0)
                        return null;
                    if (oldest.Established)
                        return Reserve(key, candidate: true);
                    victim = Detach(oldest);
                }
            }

            if (victim is not null)
                Destroy(victim);
        }
    }

    // DnsName shares the original label buffers. The index must outlive the packet.
    private Entry Reserve(DnsName key, bool candidate)
    {
        DnsName snapshot = new(key.Labels.Select(label => label.ToArray()).ToArray());
        Entry fresh = new(snapshot, clock.GetTimestamp()) { Candidate = candidate };
        occupied++;
        if (!candidate)
            Publish(fresh);
        return fresh;
    }

    private void Publish(Entry entry)
    {
        entry.Candidate = false;
        entry.Node = oldestFirst.AddLast(entry);
        entries.Add(entry.Key, entry);
    }

    private bool Available(Entry entry) => !disposed && entry.Node is not null && !Expired(entry);

    // A backward correction of the UTC clock cannot revive a lease whose expiry was observed.
    private bool Expired(Entry entry) =>
        entry.Expired |=
            entry.Expiry <= clock.GetUtcNow()
            || (
                entry.Retry is { } retry
                && clock.GetElapsedTime(retry.Started) >= NegotiationTimeout
            )
            || (!entry.Established && clock.GetElapsedTime(entry.Started) >= NegotiationTimeout);

    // A delayed send failure cannot invalidate a later negotiation step or a reused name.
    private void Abandon(Entry entry, int step)
    {
        Entry victim;
        lock (entry)
            lock (gate)
                victim = entry.Steps == step ? Detach(entry) : null;
        if (victim is not null)
            Destroy(victim);
    }

    private GssStepResult Reject(Entry entry)
    {
        lock (gate)
            Detach(entry);
        return new(GssStepStatus.Rejected);
    }

    // Under gate, unlink by identity. A detached handle never removes a replacement with the same name.
    private Entry Detach(Entry entry)
    {
        if (entry.Node is null)
            return null;
        entries.Remove(entry.Key);
        oldestFirst.Remove(entry.Node);
        entry.Node = null;
        return entry.Pins == 0 ? entry : null;
    }

    private void Release(Entry entry)
    {
        lock (gate)
        {
            entry.Pins--;
            if (entry.Pins != 0 || entry.Node is not null)
                return;
        }
        Destroy(entry);
    }

    private void Destroy(Entry entry)
    {
        try
        {
            entry.Context?.Dispose();
        }
        catch (Exception exception)
        {
            // A provider failure must not escape the timer callback or strand other expired contexts.
            logger.LogWarning(exception, "The GSS provider failed to release a retired context.");
        }
        finally
        {
            lock (gate)
                occupied--;
        }
    }

    private void Sweep()
    {
        List<Entry> victims = null;
        lock (gate)
        {
            LinkedListNode<Entry> node = oldestFirst.First;
            while (node is not null)
            {
                Entry entry = node.Value;
                node = node.Next;
                if ((disposed || Expired(entry)) && Detach(entry) is not null)
                    (victims ??= []).Add(entry);
            }
        }
        if (victims is not null)
            foreach (Entry victim in victims)
                Destroy(victim);
    }

    /// <summary>Holds the output of a truncated TKEY step until the same client retries over TCP.</summary>
    private sealed record RetryState(IPAddress Peer, byte[] Digest, byte[] Output, long Started);

    /// <summary>Tracks a single native acceptor, its negotiation deadlines and outstanding users.</summary>
    private sealed class Entry(DnsName key, long started)
    {
        public DnsName Key { get; } = key;
        public long Started { get; } = started;
        public IGssSecurityContext Context { get; set; }
        public LinkedListNode<Entry> Node { get; set; }
        public int Pins { get; set; } = 1;
        public int Steps { get; set; }
        public DateTimeOffset? Expiry { get; set; }
        public bool Expired { get; set; }
        public bool Candidate { get; set; }
        public RetryState Retry { get; set; }
        public bool Established { get; set; }
        public string Principal { get; set; }
    }

    /// <summary>Holds a single pin. All MIC operations on the underlying native handle run serially.</summary>
    private sealed class Lease(GssContextStore store, Entry entry) : GssReplyLease
    {
        public GssContextStore Store => store;
        public Entry Entry => entry;
        public bool Released { get; private set; }
        public override string Principal => entry.Principal;

        public override byte[] GetMic(ReadOnlySpan<byte> message)
        {
            lock (entry)
            {
                Check();
                try
                {
                    byte[] result = entry.Context.GetMic(message);
                    Check();
                    return result;
                }
                catch
                {
                    // RFC 3645 §5.1 retires a context that can no longer sign replies.
                    lock (store.gate)
                    {
                        entry.Expired = true;
                        store.Detach(entry);
                    }
                    throw;
                }
            }
        }

        private void Check()
        {
            lock (store.gate)
            {
                ObjectDisposedException.ThrowIf(Released || store.disposed, this);
                if (store.Expired(entry))
                    throw new AuthenticationException("The GSS context has expired.");
            }
        }

        public override void Dispose()
        {
            lock (entry)
            {
                lock (store.gate)
                {
                    if (Released)
                        return;
                    Released = true;
                }
                store.Release(entry);
            }
        }
    }
}
