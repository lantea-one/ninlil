using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Recursive.Caching;
using Ninlil.Dns.Server.Recursive.Resolution;
using Ninlil.Dns.Server.Recursive.Tests.Fakes;

namespace Ninlil.Dns.Server.Recursive.Tests;

/// <summary>
///     This class tests <see cref="RecursiveCachePrefetchService" /> as a started background
///     service, waiting out its five-second sweep interval, since there is no way to run a single
///     sweep directly. A stub cache supplies the candidates and a recording engine records the
///     prefetches.
/// </summary>
public class RecursiveCachePrefetchServiceTests
{
    /// <summary>
    ///     This class is a stub <see cref="IRecursiveCache" /> that returns a fixed candidate set
    ///     and counts calls to <see cref="GetPrefetchCandidates" />.
    /// </summary>
    private sealed class StubRecursiveCache(
        IReadOnlyList<(DnsName Name, DnsResourceRecordTypeEnum Type, DnsClassEnum Class)> candidates
    ) : IRecursiveCache
    {
        /// <summary>Counts the service's reads of the fixture candidate list.</summary>
        public int GetPrefetchCandidatesCallCount { get; private set; }

        /// <summary>
        ///     Returns no normal cache entries so the fixture isolates candidate selection.
        /// </summary>
        public RecursiveCacheEntry TryGet(
            DnsName name,
            DnsResourceRecordTypeEnum type,
            DnsClassEnum recordClass
        ) => null;

        /// <summary>
        ///     Returns no stale cache entries because the fixture tests only refresh scheduling.
        /// </summary>
        public RecursiveCacheEntry TryGetStale(
            DnsName name,
            DnsResourceRecordTypeEnum type,
            DnsClassEnum recordClass,
            TimeSpan maxStaleAge
        ) => null;

        /// <summary>
        ///     Ignores positive cache writes because the candidate list is supplied directly.
        /// </summary>
        public void StorePositive(
            DnsName name,
            DnsResourceRecordTypeEnum type,
            DnsClassEnum recordClass,
            IReadOnlyList<DnsResourceRecord> records,
            IReadOnlyList<DnsResourceRecord> dnssecRecords
        ) { }

        /// <summary>
        ///     Ignores negative cache writes because the candidate list is supplied directly.
        /// </summary>
        public void StoreNegative(
            DnsName name,
            DnsResourceRecordTypeEnum type,
            DnsClassEnum recordClass,
            DnsResponseCodeEnum responseCode,
            DnsResourceRecord soa,
            IReadOnlyList<DnsResourceRecord> dnssecRecords
        ) { }

        /// <summary>Returns zero because the fixture does not store cache entries.</summary>
        public int EvictExpiredAndOverCapacity() => 0;

        /// <summary>
        ///     Returns the candidate list and records that the service requested it.
        /// </summary>
        public IReadOnlyList<(
            DnsName Name,
            DnsResourceRecordTypeEnum Type,
            DnsClassEnum Class
        )> GetPrefetchCandidates(TimeSpan prefetchWindow, TimeSpan recentAccessWindow)
        {
            GetPrefetchCandidatesCallCount++;
            return candidates;
        }
    }

    /// <summary>
    ///     This class is a fake <see cref="IIterativeResolutionEngine" /> that records every name
    ///     <see cref="PrefetchAsync" /> is called for and throws for any name in
    ///     <paramref name="namesThatThrow" />, to show one failure does not stop the sweep.
    /// </summary>
    private sealed class RecordingIterativeResolutionEngine(IReadOnlySet<DnsName> namesThatThrow)
        : IIterativeResolutionEngine
    {
        /// <summary>
        ///     Records each candidate submitted to the fake iterative engine for prefetch.
        /// </summary>
        public ConcurrentBag<DnsName> PrefetchedNames { get; } = [];

        /// <summary>Returns a failure for lookups outside the fixture prefetch path.</summary>
        public Task<IterativeResolutionResult> ResolveAsync(
            DnsName name,
            DnsResourceRecordTypeEnum type,
            DnsClassEnum recordClass,
            bool requestDnssec,
            DnsEdnsOption clientSubnetOption = null,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(IterativeResolutionResult.ServFail());

        /// <summary>
        ///     Returns a failure when a budgeted lookup bypasses the fixture prefetch path.
        /// </summary>
        public Task<IterativeResolutionResult> ResolveAsync(
            DnsName name,
            DnsResourceRecordTypeEnum type,
            DnsClassEnum recordClass,
            bool requestDnssec,
            QueryBudget budget,
            bool forceRootStart,
            DnsEdnsOption clientSubnetOption = null,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(IterativeResolutionResult.ServFail());

        /// <summary>
        ///     Records the candidate and can fail its refresh independently of the other candidates.
        /// </summary>
        public Task<IterativeResolutionResult> PrefetchAsync(
            DnsName name,
            DnsResourceRecordTypeEnum type,
            DnsClassEnum recordClass,
            bool requestDnssec,
            CancellationToken stoppingToken = default
        )
        {
            if (namesThatThrow.Contains(name))
                throw new InvalidOperationException($"Simulated prefetch failure for {name}.");

            PrefetchedNames.Add(name);
            return Task.FromResult(IterativeResolutionResult.ServFail());
        }
    }

    private static async Task RunOneSweepAsync(
        Microsoft.Extensions.Hosting.BackgroundService service
    )
    {
        using CancellationTokenSource cts = new();
        await service.StartAsync(cts.Token);

        // The sweep interval is five seconds; wait past it for one sweep to finish.
        await Task.Delay(TimeSpan.FromSeconds(6));

        cts.Cancel();
        await service.StopAsync(CancellationToken.None);
    }

    /// <summary>
    ///     Checks that a failing refresh does not stop the same sweep from attempting every other
    ///     candidate.
    /// </summary>
    [Fact]
    public async Task OneSweepPrefetchesEveryCandidateAndIsolatesAFailingOne()
    {
        DnsName failing = DnsName.Parse("failing.example.com");
        DnsName first = DnsName.Parse("first.example.com");
        DnsName second = DnsName.Parse("second.example.com");

        StubRecursiveCache cache = new([
            (failing, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet),
            (first, DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet),
            (second, DnsResourceRecordTypeEnum.Aaaa, DnsClassEnum.Internet),
        ]);
        RecordingIterativeResolutionEngine engine = new(new HashSet<DnsName> { failing });
        RecursiveCachePrefetchService service = new(
            cache,
            engine,
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new RecursiveServerOptions { EnablePrefetch = true }
            ),
            NullLogger<RecursiveCachePrefetchService>.Instance
        );

        await RunOneSweepAsync(service);

        Assert.Contains(first, engine.PrefetchedNames);
        Assert.Contains(second, engine.PrefetchedNames);
        Assert.DoesNotContain(failing, engine.PrefetchedNames);
    }

    /// <summary>Checks that turning prefetch off prevents candidate reads.</summary>
    [Fact]
    public async Task EnablePrefetchFalseNeverConsultsTheCacheForCandidates()
    {
        StubRecursiveCache cache = new([
            (DnsName.Parse("example.com"), DnsResourceRecordTypeEnum.A, DnsClassEnum.Internet),
        ]);
        RecordingIterativeResolutionEngine engine = new(new HashSet<DnsName>());
        RecursiveCachePrefetchService service = new(
            cache,
            engine,
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new RecursiveServerOptions { EnablePrefetch = false }
            ),
            NullLogger<RecursiveCachePrefetchService>.Instance
        );

        await RunOneSweepAsync(service);

        Assert.Equal(0, cache.GetPrefetchCandidatesCallCount);
        Assert.Empty(engine.PrefetchedNames);
    }
}
