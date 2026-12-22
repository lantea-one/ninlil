using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Server.Core.ClientIdentity;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests.ClientIdentity;

/// <summary>
///     This class tests <see cref="RefreshingSnapshot{T}" /> with an in-process loader and a
///     <see cref="ManualTimeProvider" />: the first load is awaited once, later reads never
///     call the loader, a stale value is served while one background refresh runs, a change
///     request reloads, and a failed load keeps the last good value. Nothing waits on real time;
///     tests wait on <see cref="RefreshingSnapshot{T}.WhenIdleAsync" />.
/// </summary>
public sealed class RefreshingSnapshotTests
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    private readonly ManualTimeProvider _time = new();

    private int _loads;

    private Func<CancellationToken, Task<string>> _loader;

    private readonly RefreshingSnapshot<string> _snapshot;

    /// <summary>
    ///     Creates a snapshot with a controlled clock and a loader whose invocations the tests can
    ///     count.
    /// </summary>
    public RefreshingSnapshotTests()
    {
        _loader = _ => Task.FromResult("v1");
        _snapshot = new RefreshingSnapshot<string>(
            token =>
            {
                Interlocked.Increment(ref _loads);
                return _loader(token);
            },
            "empty",
            Ttl,
            _time,
            NullLogger.Instance,
            "test values"
        );
    }

    /// <summary>
    ///     All reads within one lifetime reuse the first snapshot generation.
    /// </summary>
    [Fact]
    public async Task GetAsync_ManyReadsWithinTheTimeToLive_LoadOnce()
    {
        for (int i = 0; i < 100; i++)
            Assert.Equal("v1", await _snapshot.GetAsync());

        await _snapshot.WhenIdleAsync();

        Assert.Equal(1, _loads);
    }

    /// <summary>
    ///     While a gated refresh is pending, stale readers keep receiving the old snapshot without
    ///     launching duplicate work.
    /// </summary>
    [Fact]
    public async Task GetAsync_WhenTheValueIsStale_ServesTheOldValueWhileOneBackgroundRefreshRuns()
    {
        await _snapshot.GetAsync();
        TaskCompletionSource<string> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _loader = _ =>
        {
            started.SetResult();
            return gate.Task;
        };
        _time.Advance(Ttl);

        // Many readers during the refresh get the old value and start no second load.
        Assert.Equal("v1", await _snapshot.GetAsync());
        await started.Task;
        for (int i = 0; i < 50; i++)
            Assert.Equal("v1", await _snapshot.GetAsync());
        Assert.Equal(2, _loads);

        gate.SetResult("v2");
        await _snapshot.WhenIdleAsync();

        Assert.Equal("v2", await _snapshot.GetAsync());
        Assert.Equal(2, _loads);
    }

    /// <summary>
    ///     An invalidation signal permits a refresh even before elapsed time would trigger one.
    /// </summary>
    [Fact]
    public async Task Invalidate_ReloadsWithoutWaitingForTheTimeToLive()
    {
        await _snapshot.GetAsync();
        _loader = _ => Task.FromResult("v2");

        _snapshot.Invalidate();
        await _snapshot.WhenIdleAsync();

        Assert.Equal("v2", await _snapshot.GetAsync());
    }

    /// <summary>
    ///     A refresh request during an active load schedules a subsequent generation to account
    ///     for a late write.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_WhileALoadIsRunning_LoadsAgainSoALateChangeIsSeen()
    {
        await _snapshot.GetAsync();
        TaskCompletionSource<string> gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _loader = _ =>
        {
            started.SetResult();
            return gate.Task;
        };

        _snapshot.Invalidate();
        await started.Task;
        Task second = _snapshot.RefreshAsync();
        _loader = _ => Task.FromResult("v3");
        gate.SetResult("v2");
        await second;

        Assert.Equal("v3", await _snapshot.GetAsync());
        Assert.Equal(3, _loads);
    }

    /// <summary>
    ///     A loader exception during explicit refresh leaves the last successfully loaded value in
    ///     service.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_WhenTheLoaderThrows_KeepsTheLastGoodValueAndDoesNotThrow()
    {
        await _snapshot.GetAsync();
        _loader = _ => throw new InvalidOperationException("database down");

        await _snapshot.RefreshAsync();

        Assert.Equal("v1", await _snapshot.GetAsync());
    }

    /// <summary>
    ///     A failed update suppresses repeated background attempts until the next lifetime
    ///     elapses.
    /// </summary>
    [Fact]
    public async Task GetAsync_AfterAFailedRefresh_RetriesOnlyAfterTheNextTimeToLive()
    {
        await _snapshot.GetAsync();
        _loader = _ => throw new InvalidOperationException("database down");
        _time.Advance(Ttl);
        await _snapshot.GetAsync();
        await _snapshot.WhenIdleAsync();
        Assert.Equal(2, _loads);

        for (int i = 0; i < 20; i++)
            await _snapshot.GetAsync();
        await _snapshot.WhenIdleAsync();
        Assert.Equal(2, _loads);

        _loader = _ => Task.FromResult("v2");
        _time.Advance(Ttl);
        await _snapshot.GetAsync();
        await _snapshot.WhenIdleAsync();

        Assert.Equal("v2", await _snapshot.GetAsync());
    }

    /// <summary>
    ///     A failing initial loader returns the fallback and does not start another load on the
    ///     next read.
    /// </summary>
    [Fact]
    public async Task GetAsync_WhenTheFirstLoadFails_UsesTheEmptyValueInsteadOfThrowing()
    {
        _loader = _ => throw new InvalidOperationException("database down");

        Assert.Equal("empty", await _snapshot.GetAsync());
        Assert.Equal("empty", await _snapshot.GetAsync());
        Assert.Equal(1, _loads);
    }

    /// <summary>
    ///     A loader failure publishes an error-level diagnostic while retaining normal cache
    ///     behavior.
    /// </summary>
    [Fact]
    public async Task RefreshAsync_WhenTheLoaderThrows_LogsAnError()
    {
        CapturingLogger logger = new();
        RefreshingSnapshot<string> snapshot = new(
            _ => throw new InvalidOperationException("database down"),
            "empty",
            Ttl,
            _time,
            logger,
            "test values"
        );

        await snapshot.RefreshAsync();

        Assert.Equal(LogLevel.Error, Assert.Single(logger.Levels));
    }

    /// <summary>
    ///     This class records the level of every message logged to it.
    /// </summary>
    private sealed class CapturingLogger : ILogger
    {
        /// <summary>
        ///     The severity levels captured for assertions about refresh failures.
        /// </summary>
        public List<LogLevel> Levels { get; } = [];

        /// <summary>
        ///     Returns an inert scope because these tests inspect severity alone.
        /// </summary>
        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => NullScope.Instance;

        /// <summary>
        ///     Allows the logger to capture diagnostic entries at any severity.
        /// </summary>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>
        ///     Records the severity without formatting text that the fixture does not use.
        /// </summary>
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        ) => Levels.Add(logLevel);

        /// <summary>
        ///     An inert logging scope that lets the fixture implement scope creation without extra
        ///     state.
        /// </summary>
        private sealed class NullScope : IDisposable
        {
            /// <summary>
            ///     The shared scope returned for every logger scope request.
            /// </summary>
            public static readonly NullScope Instance = new();

            /// <summary>
            ///     Scope disposal has no effect because the fixture stores no scoped state.
            /// </summary>
            public void Dispose() { }
        }
    }
}
