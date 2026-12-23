using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Caching;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests.Caching;

/// <summary>
///     This class tests <see cref="DnsCacheStore{TKey, TEntry}" />, the storage engine the
///     recursive and forwarded caches share: freshness, serve-stale retention, the size bound,
///     statistics, flushing and per-name removal. It uses a <see cref="Fakes.ManualTimeProvider" />
///     for expiry and a <see cref="Fakes.RecordingEventPublisher" /> for eviction events.
/// </summary>
public class DnsCacheStoreTests
{
    /// <summary>
    ///     Carries the cached payload so fixture lookups exercise the store independently of DNS
    ///     response encoding.
    /// </summary>
    private sealed record Entry(DateTimeOffset ExpiresAtUtc) : IDnsCacheEntry;

    private readonly ManualTimeProvider _clock = new();
    private readonly RecordingEventPublisher _publisher = new();
    private int _maxEntries = 100;
    private TimeSpan _staleRetention = TimeSpan.Zero;

    private DnsCacheStore<(DnsName Name, int Type), Entry> CreateStore() =>
        new(
            "test",
            key => key.Name,
            () => _maxEntries,
            () => _staleRetention,
            _publisher,
            "test-expired-or-capacity",
            _clock
        );

    private Entry ExpiringIn(int seconds) => new(_clock.GetUtcNow().AddSeconds(seconds));

    /// <summary>
    ///     Advancing the test clock past the entry's lifetime makes a fresh lookup miss and clear
    ///     its output.
    /// </summary>
    [Fact]
    public void TryGetFresh_ReturnsAStoredEntryUntilItExpires()
    {
        var store = CreateStore();
        DnsName name = DnsName.Parse("example.com");
        store.Set((name, 1), ExpiringIn(60));

        Assert.True(store.TryGetFresh((name, 1), out _));

        _clock.Advance(TimeSpan.FromSeconds(60));

        Assert.False(store.TryGetFresh((name, 1), out Entry expired));
        Assert.Null(expired);
    }

    /// <summary>
    ///     Letter case does not create separate cache keys for the same DNS name.
    /// </summary>
    [Fact]
    public void TryGetFresh_MatchesNamesCaseInsensitively()
    {
        var store = CreateStore();
        store.Set((DnsName.Parse("WWW.Example.COM"), 1), ExpiringIn(60));

        Assert.True(store.TryGetFresh((DnsName.Parse("www.example.com"), 1), out _));
    }

    /// <summary>
    ///     The reported snapshot includes the configured limit, current population and accumulated
    ///     lookups.
    /// </summary>
    [Fact]
    public void Statistics_CountHitsMissesAndEntries()
    {
        _maxEntries = 42;
        var store = CreateStore();
        DnsName name = DnsName.Parse("example.com");
        store.Set((name, 1), ExpiringIn(60));

        store.TryGetFresh((name, 1), out _);
        store.TryGetFresh((name, 1), out _);
        store.TryGetFresh((name, 2), out _);

        DnsCacheStatistics statistics = store.GetStatistics();
        Assert.Equal("test", statistics.Name);
        Assert.Equal(1, statistics.EntryCount);
        Assert.Equal(42, statistics.MaxEntries);
        Assert.Equal(2, statistics.Hits);
        Assert.Equal(1, statistics.Misses);
    }

    /// <summary>
    ///     An expired entry remains available as stale only while the permitted stale age holds.
    /// </summary>
    [Fact]
    public void TryGetStale_ReturnsAnExpiredEntryOnlyWithinTheStaleAge()
    {
        var store = CreateStore();
        DnsName name = DnsName.Parse("example.com");
        store.Set((name, 1), ExpiringIn(10));

        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(store.TryGetStale((name, 1), TimeSpan.FromMinutes(1), out _));

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(store.TryGetStale((name, 1), TimeSpan.FromMinutes(1), out _));
    }

    /// <summary>
    ///     A sweep preserves stale responses through retention and reports the eviction once that
    ///     period expires.
    /// </summary>
    [Fact]
    public void EvictExpiredAndOverCapacity_KeepsExpiredEntriesForTheStaleRetentionWindow()
    {
        _staleRetention = TimeSpan.FromMinutes(5);
        var store = CreateStore();
        store.Set((DnsName.Parse("example.com"), 1), ExpiringIn(10));

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, store.EvictExpiredAndOverCapacity());
        Assert.Empty(_publisher.Published);

        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(1, store.EvictExpiredAndOverCapacity());

        DnsCacheEvictedEvent evicted = Assert.IsType<DnsCacheEvictedEvent>(
            Assert.Single(_publisher.Published)
        );
        Assert.Equal("test-expired-or-capacity", evicted.Reason);
        Assert.Equal(1, evicted.EntryCount);
    }

    /// <summary>
    ///     When capacity is exceeded, the first entry to expire is removed even if other entries
    ///     were inserted earlier.
    /// </summary>
    [Fact]
    public void EvictExpiredAndOverCapacity_TrimsToTheBoundSoonestToExpireFirst()
    {
        _maxEntries = 2;
        var store = CreateStore();
        store.Set((DnsName.Parse("a.example"), 1), ExpiringIn(300));
        store.Set((DnsName.Parse("b.example"), 1), ExpiringIn(100));
        store.Set((DnsName.Parse("c.example"), 1), ExpiringIn(200));

        Assert.Equal(1, store.EvictExpiredAndOverCapacity());

        Assert.Equal(2, store.Count);
        Assert.False(store.TryGetFresh((DnsName.Parse("b.example"), 1), out _));
        Assert.True(store.TryGetFresh((DnsName.Parse("a.example"), 1), out _));
        Assert.True(store.TryGetFresh((DnsName.Parse("c.example"), 1), out _));
    }

    /// <summary>
    ///     A write-heavy cache trims and reports evictions without waiting for the eviction
    ///     worker.
    /// </summary>
    [Fact]
    public void Set_TrimsWithoutWaitingForASweepOnceTheStoreGrowsWellPastItsBound()
    {
        _maxEntries = 10;
        var store = CreateStore();

        // A burst of distinct names, as a client walking random subdomains would cause. The
        // store may overshoot a little between size checks, but never grows without limit.
        for (int i = 0; i < 1000; i++)
            store.Set((DnsName.Parse($"host{i}.example"), 1), ExpiringIn(300 + i));

        Assert.True(store.Count <= 10 + 64, $"The store held {store.Count} entries.");
        Assert.NotEmpty(_publisher.Published);
    }

    /// <summary>
    ///     Flushing clears contents and counters while reporting the removal through the event
    ///     publisher.
    /// </summary>
    [Fact]
    public void Flush_RemovesEverythingAndResetsTheCounters()
    {
        var store = CreateStore();
        DnsName name = DnsName.Parse("example.com");
        store.Set((name, 1), ExpiringIn(60));
        store.Set((name, 2), ExpiringIn(60));
        store.TryGetFresh((name, 1), out _);
        store.TryGetFresh((name, 3), out _);

        Assert.Equal(2, store.Flush());

        DnsCacheStatistics statistics = store.GetStatistics();
        Assert.Equal(0, statistics.EntryCount);
        Assert.Equal(0, statistics.Hits);
        Assert.Equal(0, statistics.Misses);
        DnsCacheEvictedEvent evicted = Assert.IsType<DnsCacheEvictedEvent>(
            Assert.Single(_publisher.Published)
        );
        Assert.Equal("test-flushed", evicted.Reason);
    }

    /// <summary>
    ///     A flush with no entries neither increments a removal count nor publishes an eviction
    ///     event.
    /// </summary>
    [Fact]
    public void Flush_OfAnEmptyStorePublishesNothing()
    {
        Assert.Equal(0, CreateStore().Flush());
        Assert.Empty(_publisher.Published);
    }

    /// <summary>
    ///     Removal is case-insensitive and applies to all matching record types without affecting
    ///     a child name.
    /// </summary>
    [Fact]
    public void RemoveName_RemovesEveryEntryForExactlyThatNameAndNothingBelowIt()
    {
        var store = CreateStore();
        store.Set((DnsName.Parse("example.com"), 1), ExpiringIn(60));
        store.Set((DnsName.Parse("example.com"), 28), ExpiringIn(60));
        store.Set((DnsName.Parse("www.example.com"), 1), ExpiringIn(60));

        Assert.Equal(2, store.RemoveName(DnsName.Parse("EXAMPLE.com.")));

        Assert.Equal(1, store.Count);
        Assert.True(store.TryGetFresh((DnsName.Parse("www.example.com"), 1), out _));
        Assert.Equal(
            "test-removed",
            Assert.IsType<DnsCacheEvictedEvent>(Assert.Single(_publisher.Published)).Reason
        );
    }

    /// <summary>
    ///     A missing name yields zero removals and preserves the existing cache population.
    /// </summary>
    [Fact]
    public void RemoveName_OfAnUncachedNameRemovesNothing()
    {
        var store = CreateStore();
        store.Set((DnsName.Parse("example.com"), 1), ExpiringIn(60));

        Assert.Equal(0, store.RemoveName(DnsName.Parse("example.org")));
        Assert.Equal(1, store.Count);
    }

    /// <summary>
    ///     Only an entry that a lookup visits receives an access timestamp.
    /// </summary>
    [Fact]
    public void Snapshot_ReportsWhenEachEntryWasLastLookedUp()
    {
        var store = CreateStore();
        DnsName looked = DnsName.Parse("looked.example");
        DnsName never = DnsName.Parse("never.example");
        store.Set((looked, 1), ExpiringIn(60));
        store.Set((never, 1), ExpiringIn(60));

        store.TryGetFresh((looked, 1), out _);

        var snapshot = store.Snapshot().ToDictionary(item => item.Key.Name);
        Assert.Equal(_clock.GetUtcNow(), snapshot[looked].LastAccessedUtc);
        Assert.Null(snapshot[never].LastAccessedUtc);
    }

    /// <summary>
    ///     A later hit replaces the earlier access time in the diagnostic view.
    /// </summary>
    [Fact]
    public void Snapshot_AfterSeveralHits_ReportsTheLatestLookupTime()
    {
        var store = CreateStore();
        DnsName name = DnsName.Parse("busy.example");
        store.Set((name, 1), ExpiringIn(600));

        store.TryGetFresh((name, 1), out _);
        _clock.Advance(TimeSpan.FromSeconds(90));
        store.TryGetFresh((name, 1), out _);

        Assert.Equal(_clock.GetUtcNow(), Assert.Single(store.Snapshot()).LastAccessedUtc);
    }

    /// <summary>
    ///     Serving an expired entry updates the diagnostic access time as a fresh hit does.
    /// </summary>
    [Fact]
    public void Snapshot_AfterAStaleLookup_ReportsTheLookupTime()
    {
        var store = CreateStore();
        DnsName name = DnsName.Parse("stale.example");
        store.Set((name, 1), ExpiringIn(10));
        _clock.Advance(TimeSpan.FromSeconds(30));

        Assert.True(store.TryGetStale((name, 1), TimeSpan.FromMinutes(1), out _));

        Assert.Equal(_clock.GetUtcNow(), Assert.Single(store.Snapshot()).LastAccessedUtc);
    }

    /// <summary>
    ///     Replacing the cached value does not erase the record of a recent lookup.
    /// </summary>
    [Fact]
    public void Set_OverAnEntryThatWasLookedUp_KeepsItsLastLookupTime()
    {
        var store = CreateStore();
        DnsName name = DnsName.Parse("refreshed.example");
        store.Set((name, 1), ExpiringIn(60));
        store.TryGetFresh((name, 1), out _);
        DateTimeOffset lookedUp = _clock.GetUtcNow();

        _clock.Advance(TimeSpan.FromSeconds(5));
        store.Set((name, 1), ExpiringIn(60));

        Assert.Equal(lookedUp, Assert.Single(store.Snapshot()).LastAccessedUtc);
    }

    /// <summary>
    ///     Reinserting a removed key begins with no access history.
    /// </summary>
    [Fact]
    public void Snapshot_AfterRemoveName_HasNoEntryAndNoLookupTimeForTheRemovedKey()
    {
        var store = CreateStore();
        DnsName gone = DnsName.Parse("gone.example");
        DnsName kept = DnsName.Parse("kept.example");
        store.Set((gone, 1), ExpiringIn(60));
        store.Set((kept, 1), ExpiringIn(60));
        store.TryGetFresh((gone, 1), out _);
        store.TryGetFresh((kept, 1), out _);

        store.RemoveName(gone);

        Assert.Equal(kept, Assert.Single(store.Snapshot()).Key.Name);

        // A key stored again after its removal starts with no lookup time.
        store.Set((gone, 1), ExpiringIn(60));
        Assert.Null(store.Snapshot().Single(item => item.Key.Name == gone).LastAccessedUtc);
    }

    /// <summary>
    ///     After flushing and reinserting a key, diagnostic snapshots show no stale access
    ///     timestamp.
    /// </summary>
    [Fact]
    public void Flush_ClearsTheEntriesAndTheirLookupTimes()
    {
        var store = CreateStore();
        DnsName name = DnsName.Parse("flushed.example");
        store.Set((name, 1), ExpiringIn(60));
        store.TryGetFresh((name, 1), out _);

        Assert.Equal(1, store.Flush());

        Assert.Empty(store.Snapshot());

        // Stored again after the flush, the key has no lookup time left over.
        store.Set((name, 1), ExpiringIn(60));
        Assert.Null(Assert.Single(store.Snapshot()).LastAccessedUtc);
    }

    /// <summary>
    ///     Parallel successful reads increment the hit count without dropping the observed access
    ///     time.
    /// </summary>
    [Fact]
    public void TryGetFresh_FromManyThreads_CountsEveryHitAndKeepsALookupTime()
    {
        var store = CreateStore();
        DnsName name = DnsName.Parse("contended.example");
        store.Set((name, 1), ExpiringIn(600));

        Parallel.For(0, 4_000, iteration => store.TryGetFresh((name, 1), out _));

        Assert.Equal(4_000, store.GetStatistics().Hits);
        Assert.Equal(_clock.GetUtcNow(), Assert.Single(store.Snapshot()).LastAccessedUtc);
    }

    /// <summary>
    ///     The eviction worker visits both configured caches and totals their removal counts.
    /// </summary>
    [Fact]
    public void DnsCacheEvictionService_SweepsEveryRegisteredCache()
    {
        FakeCache first = new("first", evicts: 2);
        FakeCache second = new("second", evicts: 3);

        DnsCacheEvictionService service = new(
            [first, second],
            NullLogger<DnsCacheEvictionService>.Instance
        );

        Assert.Equal(5, service.SweepOnce());
        Assert.Equal(1, first.Sweeps);
        Assert.Equal(1, second.Sweeps);
    }

    /// <summary>
    ///     A failed first sweep does not stop the hosted worker from trying later ticks.
    /// </summary>
    [Fact]
    public async Task DnsCacheEvictionService_KeepsSweepingAfterASweepThrows()
    {
        FakeCache cache = new("throws-once", evicts: 1, throwOnFirstSweep: true);
        DnsCacheEvictionService service = new(
            [cache],
            NullLogger<DnsCacheEvictionService>.Instance,
            TimeSpan.FromMilliseconds(10)
        );

        await service.StartAsync(CancellationToken.None);

        DateTime deadline = DateTime.UtcNow.AddSeconds(10);

        while (cache.Sweeps < 3 && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        await service.StopAsync(CancellationToken.None);

        Assert.True(cache.Sweeps >= 3, $"Only {cache.Sweeps} sweep(s) ran.");
    }

    /// <summary>
    ///     Provides a named cache with deterministic sweep results and an optional first-sweep
    ///     failure.
    /// </summary>
    private sealed class FakeCache(string name, int evicts, bool throwOnFirstSweep = false)
        : IDnsCache
    {
        /// <summary>
        ///     Counts worker sweep calls including the attempt that fails.
        /// </summary>
        public int Sweeps { get; private set; }

        /// <summary>
        ///     Supplies the fixture name that identifies the cache to the worker.
        /// </summary>
        public string Name => name;

        /// <summary>
        ///     Returns empty statistics because the eviction fixture has no stored responses.
        /// </summary>
        public DnsCacheStatistics GetStatistics() => new(name, 0, 0, 0, 0);

        /// <summary>
        ///     Returns no removals because the fixture only simulates periodic eviction.
        /// </summary>
        public int Flush() => 0;

        /// <summary>
        ///     Does not store named responses and therefore has nothing to remove.
        /// </summary>
        public int Remove(DnsName dnsName) => 0;

        /// <summary>
        ///     Records a sweep and either raises the configured first failure or returns the fixed
        ///     eviction count.
        /// </summary>
        public int EvictExpiredAndOverCapacity()
        {
            Sweeps++;

            if (throwOnFirstSweep && Sweeps == 1)
                throw new InvalidOperationException("A broken cache.");

            return evicts;
        }
    }
}
