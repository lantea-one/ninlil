namespace Ninlil.Dns.Server.Recursive.Tests.Fakes;

/// <summary>
///     This class is a clock a test moves by hand, so TTL expiry and decrement can be asserted
///     exactly and without sleeping. Its timers (and so <c>Task.Delay(delay, timeProvider)</c>)
///     fire only when <see cref="Advance" /> moves the clock past their due time.
/// </summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _lock = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    ///     This constructor starts the clock at the default instant (1 September 2026, noon UTC),
    ///     or at <paramref name="start" /> when a test needs a different one, for example to match
    ///     the validity window of signatures it built.
    /// </summary>
    public ManualTimeProvider(DateTimeOffset? start = null)
    {
        if (start is { } value)
            _now = value;
    }

    /// <summary>
    ///     This property contains how many armed timers are waiting for the clock to advance.
    /// </summary>
    public int PendingTimerCount
    {
        get
        {
            lock (_lock)
                return _timers.Count(timer => timer.IsArmed);
        }
    }

    /// <summary>Returns the clock's explicitly controlled UTC value.</summary>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>Registers a test timer whose schedule advances with the fixture clock.</summary>
    public override ITimer CreateTimer(
        TimerCallback callback,
        object state,
        TimeSpan dueTime,
        TimeSpan period
    )
    {
        ManualTimer timer = new(this, callback, state);
        lock (_lock)
            _timers.Add(timer);
        timer.Change(dueTime, period);

        return timer;
    }

    /// <summary>
    ///     This method moves the clock forward and fires every timer that has come due.
    /// </summary>
    public void Advance(TimeSpan by)
    {
        List<ManualTimer> due;

        lock (_lock)
        {
            _now += by;
            due = [.. _timers.Where(timer => timer.IsArmed && timer.DueAt <= _now)];
        }

        foreach (ManualTimer timer in due)
            timer.Fire();
    }

    /// <summary>
    ///     Schedules a callback against the fixture clock so timeout tests need no wall-clock delay.
    /// </summary>
    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object state)
        : ITimer
    {
        /// <summary>Indicates whether the timer has a scheduled firing.</summary>
        public bool IsArmed { get; private set; }

        /// <summary>Reports the next firing according to the fixture clock.</summary>
        public DateTimeOffset DueAt { get; private set; }
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        /// <summary>Arms or disarms the timer and applies its repeat interval.</summary>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._lock)
            {
                IsArmed = dueTime != Timeout.InfiniteTimeSpan;
                DueAt = owner._now + (IsArmed ? dueTime : TimeSpan.Zero);
                _period = period;
            }

            return true;
        }

        /// <summary>Updates the schedule and runs the timer callback for a due firing.</summary>
        public void Fire()
        {
            lock (owner._lock)
            {
                if (_period == Timeout.InfiniteTimeSpan || _period == TimeSpan.Zero)
                    IsArmed = false;
                else
                    DueAt = owner._now + _period;
            }

            callback(state);
        }

        /// <summary>Removes the scheduled timer from the fixture clock.</summary>
        public void Dispose()
        {
            lock (owner._lock)
            {
                IsArmed = false;
                owner._timers.Remove(this);
            }
        }

        /// <summary>
        ///     Releases the timer immediately because the fixture has no asynchronous cleanup.
        /// </summary>
        public ValueTask DisposeAsync()
        {
            Dispose();

            return ValueTask.CompletedTask;
        }
    }
}
