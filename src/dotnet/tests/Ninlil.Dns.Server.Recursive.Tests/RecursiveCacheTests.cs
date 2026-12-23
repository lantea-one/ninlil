using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Caching;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Recursive.Caching;
using Ninlil.Dns.Server.Recursive.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Recursive.Tests;

/// <summary>
///     This class tests <see cref="RecursiveCache" /> directly: storing and expiring positive
///     and negative entries, eviction and its events, serve-stale lookups and retention, prefetch
///     candidates, and the <c>IDnsCache</c> statistics, flush and removal.
/// </summary>
public class RecursiveCacheTests
{
    private static RecursiveCache CreateCache(
        int maxEntries = 100000,
        RecordingEventPublisher publisher = null,
        bool enableServeStale = false,
        TimeSpan? maxStaleServeAge = null
    ) =>
        new(
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new RecursiveServerOptions
                {
                    MaxCacheEntries = maxEntries,
                    // Serve-stale is off in this fixture (it is on by default) so an expired entry is evicted
                    // at once; the stale-retention tests below turn it on.
                    EnableServeStale = enableServeStale,
                    MaxStaleServeAge = maxStaleServeAge ?? TimeSpan.FromHours(24),
                }
            ),
            publisher ?? new RecordingEventPublisher()
        );

    private static DnsResourceRecord BuildARecord(DnsName name, uint ttl) =>
        new(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            ttl,
            DnsRecordDataCodecRegistry.Encode(
                DnsResourceRecordTypeEnum.A,
                new ARecordData(System.Net.IPAddress.Parse("192.0.2.1"))
            )
        );

    private static DnsResourceRecord BuildSoaRecord(DnsName name, uint minimumTtl) =>
        new(
            name,
            DnsResourceRecordTypeEnum.Soa,
            DnsClassEnum.Internet,
            3600,
            DnsRecordDataCodecRegistry.Encode(
                DnsResourceRecordTypeEnum.Soa,
                new SoaRecordData(
                    DnsName.Parse("ns1.example.com"),
                    DnsName.Parse("hostmaster.example.com"),
                    1,
                    3600,
                    900,
                    604800,
                    minimumTtl
                )
            )
        );

    /// <summary>Checks both positive and negative entries for the same transient exchange name.</summary>
    [Fact]
    public void Store_TkeyWithNonzeroLifetime_DoesNotCacheAnExchange()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("key.example.");
        DnsResourceRecord key = new(
            name,
            DnsResourceRecordTypeEnum.TKey,
            DnsClassEnum.Any,
            600,
            []
        );
        cache.StorePositive(name, key.Type, key.Class, [key], []);
        Assert.Null(cache.TryGet(name, key.Type, key.Class));

        cache.StoreNegative(
            name,
            key.Type,
            key.Class,
            DnsResponseCodeEnum.NxDomain,
            BuildSoaRecord(name, 300),
            []
        );
        Assert.Null(cache.TryGet(name, key.Type, key.Class));

        cache.StorePositive(name, DnsResourceRecordTypeEnum.Any, key.Class, [key], []);
        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.Any, key.Class));
    }

    /// <summary>Returns no entry when the requested cache key is absent.</summary>
    [Fact]
    public void TryGetReturnsNullForAnUnknownEntry()
    {
        RecursiveCache cache = CreateCache();

        Assert.Null(
            cache.TryGet(
                DnsName.Parse("example.com"),
                DnsResourceRecordTypeEnum.A,
                DnsClassEnum.Internet
            )
        );
    }

    /// <summary>Reads back the records saved in a positive entry.</summary>
    [Fact]
    public void StorePositiveThenTryGetReturnsTheStoredRecords()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("example.com");
        DnsResourceRecord record = BuildARecord(name, 300);

        cache.StorePositive(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet, [record], []);
        RecursiveCacheEntry entry = cache.TryGet(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet
        );

        Assert.NotNull(entry);
        Assert.False(entry.IsNegative);
        Assert.Single(entry.Records);
    }

    /// <summary>Checks that saving an empty record set leaves no positive entry.</summary>
    [Fact]
    public void StorePositiveWithNoRecordsIsANoOp()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("example.com");

        cache.StorePositive(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet, [], []);

        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>Checks that the shortest stored record TTL sets the entry lifetime.</summary>
    [Fact]
    public void StorePositiveExpiresAfterTheMinimumTtlAmongTheStoredRecords()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("example.com");
        DnsResourceRecord shortLived = BuildARecord(name, 0);

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [shortLived],
            []
        );

        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>Returns the cached negative status and its SOA proof record.</summary>
    [Fact]
    public void StoreNegativeThenTryGetReturnsANegativeEntryWithTheSoa()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("nowhere.example.com");
        DnsResourceRecord soa = BuildSoaRecord(DnsName.Parse("example.com"), 300);

        cache.StoreNegative(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            DnsResponseCodeEnum.NxDomain,
            soa,
            []
        );

        RecursiveCacheEntry entry = cache.TryGet(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet
        );

        Assert.NotNull(entry);
        Assert.True(entry.IsNegative);
        Assert.Equal(DnsResponseCodeEnum.NxDomain, entry.NegativeResponseCode);
        Assert.NotNull(entry.Soa);
    }

    /// <summary>
    ///     Uses the SOA MINIMUM value when it gives a shorter negative-cache lifetime than the record
    ///     TTL.
    /// </summary>
    [Fact]
    public void StoreNegativeExpiresAfterTheSoaMinimumTtlEvenIfTheSoaRecordsOwnTtlIsLonger()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("nowhere.example.com");
        DnsResourceRecord soa = BuildSoaRecord(DnsName.Parse("example.com"), 0);

        cache.StoreNegative(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            DnsResponseCodeEnum.NxDomain,
            soa,
            []
        );

        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>
    ///     Checks that cleanup removes expired entries and publishes the eviction event.
    /// </summary>
    [Fact]
    public void EvictExpiredAndOverCapacityRemovesExpiredEntriesAndPublishesAnEvent()
    {
        RecordingEventPublisher publisher = new();
        RecursiveCache cache = CreateCache(publisher: publisher);
        DnsName name = DnsName.Parse("example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 0)],
            []
        );

        int evicted = cache.EvictExpiredAndOverCapacity();

        Assert.Equal(1, evicted);
        Assert.Single(publisher.Published);
        Assert.IsType<DnsCacheEvictedEvent>(publisher.Published[0]);
    }

    /// <summary>
    ///     Removes the entries with the earliest expiry to bring the cache within its capacity.
    /// </summary>
    [Fact]
    public void EvictExpiredAndOverCapacityTrimsDownToCapacityByExpiryOrder()
    {
        RecursiveCache cache = CreateCache(maxEntries: 1);
        DnsName soonest = DnsName.Parse("soon.example.com");
        DnsName latest = DnsName.Parse("later.example.com");

        cache.StorePositive(
            soonest,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(soonest, 300)],
            []
        );
        cache.StorePositive(
            latest,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(latest, 3600)],
            []
        );

        int evicted = cache.EvictExpiredAndOverCapacity();

        Assert.Equal(1, evicted);
        Assert.Null(cache.TryGet(soonest, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
        Assert.NotNull(cache.TryGet(latest, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>Checks that a sweep with nothing to evict publishes no eviction event.</summary>
    [Fact]
    public void EvictExpiredAndOverCapacityDoesNothingAndPublishesNothingWhenNothingNeedsEviction()
    {
        RecordingEventPublisher publisher = new();
        RecursiveCache cache = CreateCache(publisher: publisher);
        DnsName name = DnsName.Parse("example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 3600)],
            []
        );

        int evicted = cache.EvictExpiredAndOverCapacity();

        Assert.Equal(0, evicted);
        Assert.Empty(publisher.Published);
    }

    /// <summary>
    ///     Keeps an expired entry during the interval in which stale replies may use it.
    /// </summary>
    [Fact]
    public void EvictExpiredAndOverCapacityRetainsAnExpiredEntryWithinItsStaleRetentionWindow()
    {
        RecordingEventPublisher publisher = new();
        RecursiveCache cache = CreateCache(
            publisher: publisher,
            enableServeStale: true,
            maxStaleServeAge: TimeSpan.FromHours(24)
        );
        DnsName name = DnsName.Parse("example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 0)],
            []
        );

        int evicted = cache.EvictExpiredAndOverCapacity();

        Assert.Equal(0, evicted);
        Assert.Empty(publisher.Published);
        // TryGet no longer returns it; only eviction is deferred.
        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>Removes an expired entry after the stale retention deadline.</summary>
    [Fact]
    public void EvictExpiredAndOverCapacityEvictsOnceAnEntryAgesPastItsStaleRetentionWindow()
    {
        RecordingEventPublisher publisher = new();
        RecursiveCache cache = CreateCache(
            publisher: publisher,
            enableServeStale: true,
            maxStaleServeAge: TimeSpan.Zero
        );
        DnsName name = DnsName.Parse("example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 0)],
            []
        );

        int evicted = cache.EvictExpiredAndOverCapacity();

        Assert.Equal(1, evicted);
        Assert.Single(publisher.Published);
    }

    /// <summary>Reports no stale entry for a missing cache key.</summary>
    [Fact]
    public void TryGetStaleReturnsNullForAnUnknownEntry()
    {
        RecursiveCache cache = CreateCache();

        Assert.Null(
            cache.TryGetStale(
                DnsName.Parse("example.com"),
                DnsResourceRecordTypeEnum.A,
                DnsClassEnum.Internet,
                TimeSpan.FromHours(1)
            )
        );
    }

    /// <summary>
    ///     Returns an expired entry that still falls within the allowed age for stale replies.
    /// </summary>
    [Fact]
    public void TryGetStaleReturnsAnExpiredEntryStillWithinMaxStaleAge()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("example.com");

        // A zero-TTL record is already expired by the time TryGetStale runs.
        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 0)],
            []
        );

        RecursiveCacheEntry stale = cache.TryGetStale(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            TimeSpan.FromHours(1)
        );

        Assert.NotNull(stale);
        Assert.Single(stale.Records);
    }

    /// <summary>
    ///     Sets every record returned in a stale response to the configured thirty-second TTL.
    /// </summary>
    [Fact]
    public void TryGetStaleSetsTheTtlOfEveryRecordToThirtySeconds()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 0)],
            [BuildARecord(name, 0)]
        );

        RecursiveCacheEntry stale = cache.TryGetStale(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            TimeSpan.FromHours(1)
        );

        Assert.All(stale.Records, record => Assert.Equal(30u, record.TimeToLive));
        Assert.All(stale.DnssecRecords, record => Assert.Equal(30u, record.TimeToLive));
    }

    /// <summary>Sets the SOA TTL in a stale negative response to thirty seconds.</summary>
    [Fact]
    public void TryGetStaleSetsTheSoaTtlOfANegativeEntryToThirtySeconds()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("missing.example.com");

        cache.StoreNegative(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            DnsResponseCodeEnum.NxDomain,
            BuildSoaRecord(DnsName.Parse("example.com"), 0),
            []
        );

        RecursiveCacheEntry stale = cache.TryGetStale(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            TimeSpan.FromHours(1)
        );

        Assert.NotNull(stale);
        Assert.Equal(30u, stale.Soa.TimeToLive);
    }

    /// <summary>Returns no stale entry after the allowed stale age.</summary>
    [Fact]
    public void TryGetStaleReturnsNullOnceAnEntryHasAgedPastMaxStaleAge()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 0)],
            []
        );

        // A zero-length grace window means "already past it" the instant the entry expires.
        Assert.Null(
            cache.TryGetStale(
                name,
                DnsResourceRecordTypeEnum.A,
                DnsClassEnum.Internet,
                TimeSpan.Zero
            )
        );
    }

    /// <summary>
    ///     Selects a recently accessed positive entry close to expiry for a refresh.
    /// </summary>
    [Fact]
    public void GetPrefetchCandidatesReturnsAnEntryNearingExpiryThatWasRecentlyAccessed()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("popular.example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 5)],
            []
        );
        // A lookup records the access time, which is how prefetch tells a name is still in use.
        cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet);

        var candidates = cache.GetPrefetchCandidates(
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMinutes(5)
        );

        Assert.Contains((name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet), candidates);
    }

    /// <summary>
    ///     Keeps an entry out of prefetch while it has sufficient lifetime remaining.
    /// </summary>
    [Fact]
    public void GetPrefetchCandidatesExcludesAnEntryNotYetNearExpiry()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("fresh.example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 3600)],
            []
        );
        cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet);

        var candidates = cache.GetPrefetchCandidates(
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMinutes(5)
        );

        Assert.DoesNotContain(
            (name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet),
            candidates
        );
    }

    /// <summary>Keeps an entry out of prefetch if no client has used it.</summary>
    [Fact]
    public void GetPrefetchCandidatesExcludesAnEntryThatWasNeverActuallyAccessed()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("unaccessed.example.com");

        // Stored and near expiry, but never looked up, so it has no access time.
        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 5)],
            []
        );

        var candidates = cache.GetPrefetchCandidates(
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMinutes(5)
        );

        Assert.DoesNotContain(
            (name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet),
            candidates
        );
    }

    /// <summary>Excludes negative entries from refresh candidate selection.</summary>
    [Fact]
    public void GetPrefetchCandidatesExcludesNegativeEntries()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("nowhere.example.com");
        DnsResourceRecord soa = BuildSoaRecord(DnsName.Parse("example.com"), 5);

        cache.StoreNegative(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            DnsResponseCodeEnum.NxDomain,
            soa,
            []
        );
        cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet);

        var candidates = cache.GetPrefetchCandidates(
            TimeSpan.FromSeconds(10),
            TimeSpan.FromMinutes(5)
        );

        Assert.DoesNotContain(
            (name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet),
            candidates
        );
    }

    /// <summary>
    ///     Checks the cache name and counters exposed through the common cache interface.
    /// </summary>
    [Fact]
    public void AsAnIDnsCache_ReportsStatisticsUnderTheRecursiveName()
    {
        IDnsCache cache = CreateCache(maxEntries: 500);
        RecursiveCache recursive = (RecursiveCache)cache;
        DnsName name = DnsName.Parse("example.com");

        recursive.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 300)],
            []
        );
        recursive.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet);
        recursive.TryGet(name, DnsResourceRecordTypeEnum.Aaaa, DnsClassEnum.Internet);

        DnsCacheStatistics statistics = cache.GetStatistics();
        Assert.Equal("recursive", cache.Name);
        Assert.Equal(1, statistics.EntryCount);
        Assert.Equal(500, statistics.MaxEntries);
        Assert.Equal(1, statistics.Hits);
        Assert.Equal(1, statistics.Misses);
    }

    /// <summary>Empties the recursive cache when the common cache interface flushes it.</summary>
    [Fact]
    public void AsAnIDnsCache_FlushEmptiesTheCache()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("example.com");
        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 300)],
            []
        );

        Assert.Equal(1, cache.Flush());
        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>
    ///     Removes all cached types for the selected name while retaining another name's entries.
    /// </summary>
    [Fact]
    public void AsAnIDnsCache_RemoveForgetsEveryTypeForOneNameOnly()
    {
        RecursiveCache cache = CreateCache();
        DnsName name = DnsName.Parse("example.com");
        DnsName other = DnsName.Parse("www.example.com");
        DnsResourceRecord soa = BuildSoaRecord(name, 300);

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 300)],
            []
        );
        cache.StoreNegative(
            name,
            DnsResourceRecordTypeEnum.Aaaa,
            DnsClassEnum.Internet,
            DnsResponseCodeEnum.NoError,
            soa,
            []
        );
        cache.StorePositive(
            other,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(other, 300)],
            []
        );

        Assert.Equal(2, cache.Remove(DnsName.Parse("Example.COM")));
        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.Aaaa, DnsClassEnum.Internet));
        Assert.NotNull(cache.TryGet(other, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>Subtracts elapsed cache age from the remaining TTL on lookup.</summary>
    [Fact]
    public void TryGetReducesTheTtlsByTheTimeTheEntryHasBeenCached()
    {
        ManualTimeProvider clock = new();
        RecursiveCache cache = new(
            new StaticOptionsMonitor<RecursiveServerOptions>(new RecursiveServerOptions()),
            new RecordingEventPublisher(),
            clock
        );
        DnsName name = DnsName.Parse("example.com");
        DnsName missing = DnsName.Parse("missing.example.com");
        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 300)],
            []
        );
        cache.StoreNegative(
            missing,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            DnsResponseCodeEnum.NxDomain,
            BuildSoaRecord(name, 600),
            []
        );

        clock.Advance(TimeSpan.FromSeconds(100));

        RecursiveCacheEntry positive = cache.TryGet(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet
        );
        RecursiveCacheEntry negative = cache.TryGet(
            missing,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet
        );

        Assert.Equal(200u, Assert.Single(positive.Records).TimeToLive);
        Assert.Equal(3500u, negative.Soa.TimeToLive);
    }

    private static DnsResourceRecord BuildSignature(
        DnsName name,
        uint originalTtl,
        DateTimeOffset expiration
    ) =>
        new(
            name,
            DnsResourceRecordTypeEnum.RrSig,
            DnsClassEnum.Internet,
            originalTtl,
            DnsRecordDataCodecRegistry.Encode(
                DnsResourceRecordTypeEnum.RrSig,
                new RrSigRecordData(
                    DnsResourceRecordTypeEnum.A,
                    DnssecAlgorithmEnum.Ed25519,
                    (byte)name.Labels.Count,
                    originalTtl,
                    (uint)expiration.ToUnixTimeSeconds(),
                    (uint)expiration.AddDays(-30).ToUnixTimeSeconds(),
                    1,
                    DnsName.Parse("example.com"),
                    [1]
                )
            )
        );

    private static RecursiveCache CreateCacheWithClock(ManualTimeProvider clock) =>
        new(
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new RecursiveServerOptions { EnableServeStale = false }
            ),
            new RecordingEventPublisher(),
            clock
        );

    /// <summary>
    ///     Expires positive records when the covering signature expires before the record TTL.
    /// </summary>
    [Fact]
    public void StorePositive_WithASignatureExpiringBeforeTheTtl_ExpiresWithTheSignature()
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        RecursiveCache cache = CreateCacheWithClock(clock);
        DnsName name = DnsName.Parse("www.example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 3600)],
            [BuildSignature(name, 3600, clock.GetUtcNow().AddSeconds(60))]
        );

        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.NotNull(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>Caps the positive lifetime at a lower original TTL from the signature.</summary>
    [Fact]
    public void StorePositive_WithALowerSignatureOriginalTtl_ExpiresAtTheOriginalTtl()
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        RecursiveCache cache = CreateCacheWithClock(clock);
        DnsName name = DnsName.Parse("www.example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 3600)],
            [BuildSignature(name, 120, clock.GetUtcNow().AddDays(10))]
        );

        clock.Advance(TimeSpan.FromSeconds(121));

        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>
    ///     Expires a negative response at the covering signature deadline when it occurs first.
    /// </summary>
    [Fact]
    public void StoreNegative_WithASignatureExpiringBeforeTheTtl_ExpiresWithTheSignature()
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        RecursiveCache cache = CreateCacheWithClock(clock);
        DnsName name = DnsName.Parse("missing.example.com");

        cache.StoreNegative(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            DnsResponseCodeEnum.NxDomain,
            BuildSoaRecord(DnsName.Parse("example.com"), 3600),
            [BuildSignature(name, 3600, clock.GetUtcNow().AddSeconds(60))]
        );

        clock.Advance(TimeSpan.FromSeconds(61));

        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>Uses the unsigned positive record's TTL to set its lifetime.</summary>
    [Fact]
    public void StorePositive_WithoutSignatures_KeepsTheRecordTtl()
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        RecursiveCache cache = CreateCacheWithClock(clock);
        DnsName name = DnsName.Parse("www.example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, 3600)],
            []
        );

        clock.Advance(TimeSpan.FromSeconds(3000));

        Assert.NotNull(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>Caps the largest positive TTL at seven days.</summary>
    [Fact]
    public void StorePositive_WithTheLargestTtl_ExpiresAfterSevenDays()
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        RecursiveCache cache = CreateCacheWithClock(clock);
        DnsName name = DnsName.Parse("www.example.com");

        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [BuildARecord(name, int.MaxValue)],
            []
        );

        clock.Advance(TimeSpan.FromDays(7) - TimeSpan.FromSeconds(1));
        Assert.NotNull(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>Caps a negative lifetime derived from a large SOA TTL at seven days.</summary>
    [Fact]
    public void StoreNegative_WithAHugeSoaTtl_ExpiresAfterSevenDays()
    {
        ManualTimeProvider clock = new(DateTimeOffset.UtcNow);
        RecursiveCache cache = CreateCacheWithClock(clock);
        DnsName name = DnsName.Parse("missing.example.com");
        DnsResourceRecord template = BuildSoaRecord(DnsName.Parse("example.com"), int.MaxValue);
        DnsResourceRecord soa = new(
            template.Name,
            template.Type,
            template.Class,
            int.MaxValue,
            template.Data
        );

        cache.StoreNegative(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            DnsResponseCodeEnum.NxDomain,
            soa,
            []
        );

        clock.Advance(TimeSpan.FromDays(7) + TimeSpan.FromSeconds(1));
        Assert.Null(cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet));
    }

    /// <summary>The same lifetime policy applies to positive answers and SOA-based negative answers.</summary>
    [Theory]
    [InlineData(120, 0, 10, 120)]
    [InlineData(0, 30, 300, 30)]
    [InlineData(30, 60, 45, 45)]
    public void Store_WithLifetimeBounds_ClampsPositiveAndNegativeEntries(
        int minimum,
        int maximum,
        uint supplied,
        uint expected
    )
    {
        ManualTimeProvider clock = new();
        RecursiveServerOptions options = new()
        {
            MinimumCacheTimeToLive = TimeSpan.FromSeconds(minimum),
            MaximumCacheTimeToLive = TimeSpan.FromSeconds(maximum),
        };
        RecursiveCache cache = new(
            new StaticOptionsMonitor<RecursiveServerOptions>(options),
            new RecordingEventPublisher(),
            clock
        );
        DnsName name = DnsName.Parse("example.com");
        DnsName missing = DnsName.Parse("missing.example.com");
        DnsResourceRecord original = BuildARecord(name, supplied);
        cache.StorePositive(
            name,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            [original],
            []
        );
        cache.StoreNegative(
            missing,
            DnsResourceRecordTypeEnum.A,
            DnsClassEnum.Internet,
            DnsResponseCodeEnum.NxDomain,
            BuildSoaRecord(name, supplied),
            []
        );
        clock.Advance(TimeSpan.FromSeconds(expected - 1));
        RecursiveCacheEntry Find(DnsName n) =>
            cache.TryGet(n, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet);
        Assert.Equal(1u, Assert.Single(Find(name).Records).TimeToLive);
        Assert.Equal(supplied, original.TimeToLive);
        Assert.True(Find(missing).IsNegative);
        if (maximum == expected)
            Assert.Equal(1u, Find(missing).Soa.TimeToLive);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(Find(name));
        Assert.Null(Find(missing));
    }

    /// <summary>Zero TTL and signature limits still take priority over a configured floor.</summary>
    [Fact]
    public void Store_WithMinimum_PreservesZeroAndSignatureExpiry()
    {
        ManualTimeProvider clock = new();
        RecursiveCache cache = new(
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new RecursiveServerOptions { MinimumCacheTimeToLive = TimeSpan.FromHours(2) }
            ),
            new RecordingEventPublisher(),
            clock
        );
        DnsName name = DnsName.Parse("example.com");
        void Store(uint ttl) =>
            cache.StorePositive(
                name,
                DnsResourceRecordTypeEnum.A,
                DnsClassEnum.Internet,
                [BuildARecord(name, ttl)],
                [BuildSignature(name, 120, clock.GetUtcNow().AddSeconds(35))]
            );
        RecursiveCacheEntry Find() =>
            cache.TryGet(name, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet);
        Store(0);
        Assert.Null(Find());
        Store(5);
        Assert.Equal(5u, Assert.Single(Find().Records).TimeToLive);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Null(Find());
        Store(600);
        clock.Advance(TimeSpan.FromSeconds(35));
        Assert.Null(Find());
    }
}
