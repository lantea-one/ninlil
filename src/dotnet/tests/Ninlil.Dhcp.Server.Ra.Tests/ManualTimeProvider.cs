// Define our namespace.
namespace Ninlil.Dhcp.Server.Ra.Tests;

/// <summary>
///     Tests move this clock by hand to control send windows and scheduled delays.
///     <see cref="Advance" /> fires every due timer, including those registered by
///     <see cref="Task.Delay(TimeSpan, TimeProvider, CancellationToken)" />.
/// </summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private readonly Lock _lock = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        lock (_lock)
            return _now;
    }

    /// <summary>
    ///     This property contains the number of timers that are armed and have not fired.
    /// </summary>
    public int PendingTimers
    {
        get
        {
            lock (_lock)
                return _timers.Count(timer => timer.IsArmed);
        }
    }

    /// <inheritdoc />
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
    ///     This method moves the clock forward and fires due timers in deadline order.
    /// </summary>
    public void Advance(TimeSpan amount)
    {
        List<ManualTimer> due;

        lock (_lock)
        {
            _now += amount;
            due = _timers.Where(timer => timer.IsArmed && timer.DueAt <= _now).ToList();
        }

        foreach (ManualTimer timer in due.OrderBy(timer => timer.DueAt))
            timer.Fire();
    }

    /// <summary>
    ///     This class is a one-shot timer (a period is ignored) that fires only when
    ///     <see cref="Advance" /> reaches its due time.
    /// </summary>
    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object state)
        : ITimer
    {
        /// <summary>
        ///     Indicates whether the owner's next clock advance can select this timer.
        /// </summary>
        public bool IsArmed { get; private set; }

        /// <summary>
        ///     Specifies the absolute deadline against which the owner compares its fake clock.
        /// </summary>
        public DateTimeOffset DueAt { get; private set; }

        /// <summary>
        ///     Sets the one-shot deadline against the fake clock and disarms on an infinite due
        ///     time.
        /// </summary>
        /// <param name="dueTime">The relative deadline, or infinite to disarm.</param>
        /// <param name="period">Ignored because this fixture uses one-shot timers.</param>
        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._lock)
            {
                IsArmed = dueTime != Timeout.InfiniteTimeSpan;
                DueAt = owner._now + (IsArmed ? dueTime : TimeSpan.Zero);
            }

            return true;
        }

        /// <summary>
        ///     Disarms under the clock lock and invokes the one-shot callback outside that lock.
        /// </summary>
        public void Fire()
        {
            lock (owner._lock)
            {
                if (!IsArmed)
                    return;

                IsArmed = false;
            }

            callback(state);
        }

        /// <summary>
        ///     Removes the timer from the owner's collection and prevents a scheduled callback from
        ///     firing.
        /// </summary>
        public void Dispose()
        {
            lock (owner._lock)
            {
                IsArmed = false;
                owner._timers.Remove(this);
            }
        }

        /// <summary>
        ///     Disarms and removes the timer synchronously because the fixture has no asynchronous
        ///     resources.
        /// </summary>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
