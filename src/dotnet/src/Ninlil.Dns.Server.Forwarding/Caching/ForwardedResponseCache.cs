using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Caching;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Recursive;
using Ninlil.Dns.Server.Recursive.Caching;
using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Caching;

/// <summary>
///     This class caches whole forwarded answers, so a repeat of the same question is answered
///     locally until the answer's TTL runs out. <see cref="ForwarderQueryResolver" /> uses it
///     through <see cref="IForwardedResponseCache" />, and the cache endpoint and
///     <see cref="DnsCacheEvictionService" /> through <see cref="IDnsCache" />. It stores through
///     the same <see cref="DnsCacheStore{TKey, TEntry}" /> as the recursive cache, so expiry, the
///     size bound, serve-stale retention, eviction events, flushing and per-name removal behave
///     the same for both.
///     <para>
///         <b>Why a response cache and not the recursive RRset cache.</b> The recursive cache
///         holds single RRsets that the iterative engine assembles into answers. A forwarder hands
///         back a finished message (a CNAME chain, its RRSIGs when DO was set, an SOA and NSEC
///         proof for a negative answer) whose content depends on the DO and CD bits,
///         on which forwarder set answered and on the ECS subnet sent. Splitting that into
///         RRsets would lose the DNSSEC and negative-answer framing, and would let a
///         conditional forwarder's answer leak into the global view, so the cache keeps the
///         whole message under a key that captures all of those inputs
///         (<see cref="ForwardedResponseCacheKey" />).
///     </para>
///     <para>
///         <b>What is never cached.</b> Only the upstream's answer is stored, before anything
///         client-specific happens to it, together with whether this server validated it as
///         Secure; each hit is shaped for the client that asked (see
///         <see cref="ForwardedResponseShaper" />). The pipeline applies response filtering, CNAME-cloaking
///         checks and cookies to whatever the dispatcher returns, on a cache hit as on a fresh
///         answer, so every client still gets its own block lists. A
///         truncated or TSIG-signed answer, SERVFAIL, REFUSED and every other error code, a
///         negative answer without an SOA to bound it, and a TTL of zero are not cached (see
///         <see cref="ComputeLifetime" />). A forwarder that failed or answered with bogus DNSSEC
///         never reaches this cache at all.
///     </para>
/// </summary>
public sealed class ForwardedResponseCache : IForwardedResponseCache, IDnsCache
{
    /// <summary>
    ///     This constant contains this cache's <see cref="IDnsCache.Name" />.
    /// </summary>
    public const string CacheName = "forwarded";

    /// <summary>
    ///     This field contains the longest a positive answer is cached, however long its TTL:
    ///     seven days, the cap RFC 8767 §4 recommends, so a misconfigured multi-year TTL cannot
    ///     pin an answer in memory indefinitely.
    /// </summary>
    public static readonly TimeSpan MaxPositiveLifetime = TimeSpan.FromDays(7);

    /// <summary>
    ///     This field contains the longest a negative (NXDOMAIN or NODATA) answer is cached:
    ///     three hours, the upper end of what RFC 2308 §5 recommends, so a name that is created
    ///     after a lookup failed becomes visible within a bounded time.
    /// </summary>
    public static readonly TimeSpan MaxNegativeLifetime = TimeSpan.FromHours(3);

    /// <summary>
    ///     This constant contains the TTL given to every record of a stale answer: thirty
    ///     seconds, the value RFC 8767 §4 recommends.
    /// </summary>
    public const uint StaleAnswerTtlSeconds = 30;

    private readonly IForwardedResponseSharedStore _sharedStore;

    // Bounds both the command backlog and the number of full-sized DNS messages retained
    // while a Valkey server takes longer to answer than the query path can wait.
    internal const int MaximumPendingSharedOperations = 32;
    private int _pendingSharedOperations;
    private static readonly TimeSpan SharedTimeout = TimeSpan.FromMilliseconds(50);
    private readonly Lock _removalLock = new();
    private readonly Dictionary<DnsName, long> _removedAt = new();
    private long _flushedAt;
    private readonly IOptionsMonitor<ForwardingOptions> _forwardingOptions;
    private readonly IOptionsMonitor<RecursiveServerOptions> _recursiveOptions;
    private readonly DnsCacheStore<ForwardedResponseCacheKey, ForwardedResponseCacheEntry> _store;

    /// <summary>
    ///     This constructor builds an empty cache.
    /// </summary>
    /// <param name="forwardingOptions">
    ///     The live <see cref="ForwardingOptions.EnableCache" /> switch and
    ///     <see cref="ForwardingOptions.MaxCacheEntries" /> bound.
    /// </param>
    /// <param name="recursiveOptions">
    ///     The serve-stale switch and window (<see cref="RecursiveServerOptions.EnableServeStale" />,
    ///     <see cref="RecursiveServerOptions.MaxStaleServeAge" />). Serve-stale is one server-wide
    ///     policy, so forwarded answers follow the recursive setting.
    /// </param>
    /// <param name="eventPublisher">The publisher eviction events go out through.</param>
    /// <param name="timeProvider">The clock, replaceable in tests; the system clock by default.</param>
    /// <param name="sharedStore">Optional shared cache for other forwarding instances.</param>
    public ForwardedResponseCache(
        IOptionsMonitor<ForwardingOptions> forwardingOptions,
        IOptionsMonitor<RecursiveServerOptions> recursiveOptions,
        IDnsServerEventPublisher eventPublisher,
        TimeProvider timeProvider = null,
        IForwardedResponseSharedStore sharedStore = null
    )
    {
        _sharedStore = sharedStore;
        _forwardingOptions = forwardingOptions;
        _recursiveOptions = recursiveOptions;
        _store = new DnsCacheStore<ForwardedResponseCacheKey, ForwardedResponseCacheEntry>(
            CacheName,
            key => key.Name,
            () => forwardingOptions.CurrentValue.MaxCacheEntries,
            () => StaleWindow,
            eventPublisher,
            "forwarded-expired-or-capacity",
            timeProvider
        );
    }

    /// <inheritdoc />
    public string Name => CacheName;

    /// <summary>
    ///     This property contains how long past expiry an answer may still be served stale, or
    ///     zero when serve-stale is off.
    /// </summary>
    private TimeSpan StaleWindow =>
        _recursiveOptions.CurrentValue.EnableServeStale
            ? _recursiveOptions.CurrentValue.MaxStaleServeAge
            : TimeSpan.Zero;

    /// <inheritdoc />
    public DnsMessage TryGet(ForwardedResponseCacheKey key, DnsMessage request)
    {
        if (!_forwardingOptions.CurrentValue.EnableCache)
            return null;

        return _store.TryGetFresh(key, out ForwardedResponseCacheEntry entry)
            ? entry.BuildResponse(request, _store.UtcNow)
            : null;
    }

    /// <inheritdoc />
    public DnsMessage TryGetStale(ForwardedResponseCacheKey key, DnsMessage request)
    {
        if (!_forwardingOptions.CurrentValue.EnableCache)
            return null;

        TimeSpan staleWindow = StaleWindow;

        if (staleWindow <= TimeSpan.Zero)
            return null;

        return _store.TryGetStale(key, staleWindow, out ForwardedResponseCacheEntry entry)
            ? entry.BuildStaleResponse(request, StaleAnswerTtlSeconds)
            : null;
    }

    /// <inheritdoc />
    public bool TryStore(
        ForwardedResponseCacheKey key,
        DnsMessage response,
        bool isSecure = false
    ) => StoreLocal(key, response, isSecure, _store.UtcNow) is not null;

    private ForwardedResponseCacheEntry StoreLocal(
        ForwardedResponseCacheKey key,
        DnsMessage response,
        bool isSecure,
        DateTimeOffset now
    )
    {
        ForwardingOptions current = _forwardingOptions.CurrentValue;
        if (!current.EnableCache)
            return null;

        CacheLifetimeBounds bounds = new(
            current.MinimumCacheTimeToLive,
            current.MaximumCacheTimeToLive
        );
        if (bounds.MinimumSeconds > 0 && (isSecure || HasSignatures(response)))
            bounds = bounds.WithoutMinimum();

        DnsQuestion question = new(key.Name, key.Type, key.Class);
        if (ComputeBoundedLifetime(question, response, now, bounds) is not { } lifetime)
            return null;

        ForwardedResponseCacheEntry entry = new(response, now, now + lifetime, isSecure, bounds);
        _store.Set(key, entry);
        return entry;
    }

    internal static bool HasSignatures(DnsMessage response) =>
        response
            .Answers.Concat(response.AuthorityRecords)
            .Concat(response.AdditionalRecords)
            .Any(record => record.Type == DnsResourceRecordTypeEnum.RrSig);

    /// <inheritdoc />
    public bool SharesAnswers => _sharedStore is not null;

    /// <inheritdoc />
    public async ValueTask<DnsMessage> TryGetSharedAsync(
        ForwardedResponseCacheKey key,
        DnsMessage request,
        CancellationToken stoppingToken
    )
    {
        if (
            !SharesAnswers
            || !_forwardingOptions.CurrentValue.EnableCache
            || !TryReserveSharedOperation()
        )
            return null;

        Task<byte[]> read = null;
        try
        {
            read = _sharedStore.GetAsync(key);
            byte[] value = await read.WaitAsync(SharedTimeout, stoppingToken);
            var entry = SharedForwardedAnswer.Decode(value, key, _store.UtcNow);
            if (entry is null)
                return null;

            // Serialize admission with explicit invalidation. A response arriving after a
            // flush cannot put an older answer back in this instance's local cache.
            lock (_removalLock)
            {
                DateTimeOffset now = _store.UtcNow;
                if (
                    entry.StoredAtUtc.UtcTicks
                        <= Math.Max(_flushedAt, _removedAt.GetValueOrDefault(key.Name))
                    || entry.ExpiresAtUtc <= now
                    || !_forwardingOptions.CurrentValue.EnableCache
                )
                    return null;
                _store.Set(key, entry);
                return entry.BuildResponse(request, now);
            }
        }
        catch (Exception exception) when (IsSharedStoreFailure(exception))
        {
            return null;
        }
        finally
        {
            ReleaseWhenFinished(read);
        }
    }

    /// <inheritdoc />
    public async ValueTask StoreAsync(
        ForwardedResponseCacheKey key,
        DnsMessage response,
        bool isSecure,
        CancellationToken stoppingToken
    )
    {
        DateTimeOffset now = _store.UtcNow;
        if (
            StoreLocal(key, response, isSecure, now) is not { } entry
            || !SharesAnswers
            || !TryReserveSharedOperation()
        )
            return;

        Task write = null;
        try
        {
            byte[] value = entry.Encode();
            if (value is not null)
            {
                write = _sharedStore.SetAsync(key, value, entry.ExpiresAtUtc - now);
                await write.WaitAsync(SharedTimeout, stoppingToken);
            }
        }
        catch (Exception exception) when (IsSharedStoreFailure(exception))
        {
            // Local storage succeeded. A slow or disconnected peer cache cannot undo it.
        }
        finally
        {
            ReleaseWhenFinished(write);
        }
    }

    private bool TryReserveSharedOperation()
    {
        if (Interlocked.Increment(ref _pendingSharedOperations) <= MaximumPendingSharedOperations)
            return true;

        Interlocked.Decrement(ref _pendingSharedOperations);
        return false;
    }

    private void ReleaseWhenFinished(Task operation)
    {
        // WaitAsync only cancels the caller's wait. The Redis command still owns its slot
        // until it completes, and a failure after the deadline still needs an observer.
        if (operation is null || operation.IsCompleted)
        {
            _ = operation?.Exception;
            Interlocked.Decrement(ref _pendingSharedOperations);
            return;
        }

        _ = operation.ContinueWith(
            static (completed, state) =>
            {
                _ = completed.Exception;
                Interlocked.Decrement(ref ((ForwardedResponseCache)state)._pendingSharedOperations);
            },
            this,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
    }

    private static bool IsSharedStoreFailure(Exception exception) =>
        exception
            is RedisException
                or IOException
                or TimeoutException
                or InvalidOperationException
                or FormatException
                or OverflowException
                or ArgumentException
                or NotSupportedException;

    /// <summary>
    ///     This method decides whether an upstream answer may be cached at all and, if so, for
    ///     how long.
    ///     <list type="bullet">
    ///         <item>
    ///             A positive answer (NOERROR with a record of the queried type, or any record for
    ///             an ANY query) lives for the
    ///             lowest TTL of any record in it, capped at <see cref="MaxPositiveLifetime" />:
    ///             the whole message is served as one, so it must not outlive its shortest-lived
    ///             part.
    ///         </item>
    ///         <item>
    ///             A negative answer (NXDOMAIN, or NOERROR without a record of the queried type:
    ///             NODATA, possibly after a CNAME) lives per RFC 2308 §5 for the lesser of the SOA
    ///             MINIMUM field and the lowest TTL of any record in the message, capped at
    ///             <see cref="MaxNegativeLifetime" />. Without an SOA there is nothing to bound it
    ///             by, and RFC 2308 says not to cache it.
    ///         </item>
    ///         <item>
    ///             Either kind is also capped like a validated RRset (RFC 4035 §5.3.3): at the
    ///             smallest Original TTL of any RRSIG in the message and not past the earliest
    ///             RRSIG expiration. Without the cap, an answer cached as Secure would be served
    ///             with AD after its signatures ran out.
    ///         </item>
    ///         <item>
    ///             Anything else is not cached: SERVFAIL, REFUSED, FORMERR, NOTIMP and every other
    ///             code, a truncated answer (incomplete), a TSIG-signed one (signed for one
    ///             transaction only), or a lifetime of zero.
    ///         </item>
    ///     </list>
    /// </summary>
    /// <param name="question">The question the answer is for.</param>
    /// <param name="response">The upstream answer.</param>
    /// <param name="now">The current time on the cache's clock, which RRSIG expirations are measured against.</param>
    /// <returns>How long to cache it, or <see langword="null" /> when it must not be cached.</returns>
    public static TimeSpan? ComputeLifetime(
        DnsQuestion question,
        DnsMessage response,
        DateTimeOffset now
    ) => ComputeBoundedLifetime(question, response, now, default);

    internal static TimeSpan? ComputeBoundedLifetime(
        DnsQuestion question,
        DnsMessage response,
        DateTimeOffset now,
        CacheLifetimeBounds bounds
    )
    {
        if (
            response.IsTruncated
            || response.Tsig is not null
            || question.Type == DnsResourceRecordTypeEnum.TKey
        )
            return null;

        if (
            response.ResponseCode
            is not (DnsResponseCodeEnum.NoError or DnsResponseCodeEnum.NxDomain)
        )
            return null;

        // The OPT pseudo-record's "TTL" field carries EDNS flags rather than a lifetime, so it
        // never counts, should a decoder ever leave it among the ordinary records.
        List<DnsResourceRecord> records =
        [
            .. response
                .Answers.Concat(response.AuthorityRecords)
                .Concat(response.AdditionalRecords)
                .Where(record => record.Type != DnsResourceRecordTypeEnum.Opt),
        ];

        // RFC 2930 §3 keeps TKEY out of caches, even when it accompanies another answer.
        if (records.Exists(record => record.Type == DnsResourceRecordTypeEnum.TKey))
            return null;

        bool answersQuestion =
            response.ResponseCode == DnsResponseCodeEnum.NoError
            && response.Answers.Any(record =>
                record.Type == question.Type || question.Type == DnsResourceRecordTypeEnum.Any
            );

        TimeSpan lifetime;

        if (answersQuestion)
        {
            lifetime = TimeSpan.FromSeconds(bounds.Apply(records.Min(record => record.TimeToLive)));

            if (lifetime > MaxPositiveLifetime)
                lifetime = MaxPositiveLifetime;
        }
        else
        {
            DnsResourceRecord soa = response.AuthorityRecords.FirstOrDefault(record =>
                record.Type == DnsResourceRecordTypeEnum.Soa
            );

            if (
                soa is null
                || DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Soa, soa.Data)
                    is not SoaRecordData soaData
            )
                return null;

            uint seconds = Math.Min(
                soaData.MinimumTtlSeconds,
                records.Min(record => record.TimeToLive)
            );
            lifetime = TimeSpan.FromSeconds(bounds.Apply(seconds));

            if (lifetime > MaxNegativeLifetime)
                lifetime = MaxNegativeLifetime;
        }

        foreach (DnsResourceRecord record in records)
        {
            if (
                record.Type != DnsResourceRecordTypeEnum.RrSig
                || DnsRecordDataCodecRegistry.Decode(record.Type, record.Data)
                    is not RrSigRecordData signature
            )
                continue;

            TimeSpan originalTtl = TimeSpan.FromSeconds(signature.OriginalTimeToLiveSeconds);
            TimeSpan untilExpiration =
                DateTimeOffset.FromUnixTimeSeconds(signature.SignatureExpiration) - now;

            if (originalTtl < lifetime)
                lifetime = originalTtl;

            if (untilExpiration < lifetime)
                lifetime = untilExpiration;
        }

        return lifetime > TimeSpan.Zero ? lifetime : null;
    }

    internal DateTimeOffset UtcNow => _store.UtcNow;

    internal IEnumerable<(
        ForwardedResponseCacheKey Key,
        ForwardedResponseCacheEntry Entry
    )> FreshEntries()
    {
        DateTimeOffset now = UtcNow;
        foreach (var item in _store.Snapshot())
            if (
                item.Entry.ExpiresAtUtc > now
                && (!item.Key.Validated || item.Key.ValidationPolicy is not null)
            )
                yield return (item.Key, item.Entry);
    }

    internal void Restore(ForwardedResponseCacheKey key, ForwardedResponseCacheEntry entry) =>
        _store.Set(key, entry);

    /// <inheritdoc />
    public DnsCacheStatistics GetStatistics() => _store.GetStatistics();

    /// <inheritdoc />
    public int Flush()
    {
        if (!SharesAnswers)
            return _store.Flush();
        lock (_removalLock)
        {
            _flushedAt = _store.UtcNow.UtcTicks;
            _removedAt.Clear();
            return _store.Flush();
        }
    }

    /// <inheritdoc />
    public int Remove(DnsName name)
    {
        if (!SharesAnswers)
            return _store.RemoveName(name);
        lock (_removalLock)
        {
            long now = _store.UtcNow.UtcTicks;
            _removedAt[name] = now;
            // Bound invalidation metadata even if an operator removes names that never existed.
            // A global cutoff at capacity conservatively bypasses older peer entries.
            if (_removedAt.Count > Math.Max(1, _forwardingOptions.CurrentValue.MaxCacheEntries))
            {
                _flushedAt = now;
                _removedAt.Clear();
            }
            return _store.RemoveName(name);
        }
    }

    /// <inheritdoc />
    public int EvictExpiredAndOverCapacity() => _store.EvictExpiredAndOverCapacity();
}
