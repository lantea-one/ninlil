// Define our namespace.
namespace Ninlil.Dns.Server.RateLimiting;

/// <summary>
///     Shares the latest Valkey totals with the query path. A new connection generation makes
///     every total from an interrupted synchronisation pass ineligible without taking bucket locks.
/// </summary>
internal sealed class SharedDnsRateLimitState(TimeProvider timeProvider)
{
    private int generation;

    /// <summary>Gets the current wall-clock time used to name matching windows on all peers.</summary>
    public long NowMilliseconds => timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

    /// <summary>Starts or continues synchronisation and returns its generation.</summary>
    public int BeginSynchronisation()
    {
        int current = Volatile.Read(ref generation);
        return (current & 1) != 0 ? current : Interlocked.Increment(ref generation);
    }

    /// <summary>Invalidates pending spend and shared denials from the interrupted generation.</summary>
    public void FallBackToLocal()
    {
        if ((Volatile.Read(ref generation) & 1) != 0)
            Interlocked.Increment(ref generation);
    }

    /// <summary>
    ///     Lets a locally permitted query spend one unit unless the shared budget has been exceeded.
    ///     The caller serializes updates to a bucket. The synchroniser drains spend independently.
    /// </summary>
    public bool TrySpend(ref SharedDnsRateLimitWindow slot, TimeSpan duration, double limit)
    {
        int current = Volatile.Read(ref generation);
        if ((current & 1) == 0 || duration <= TimeSpan.Zero)
            return true;

        long milliseconds = (long)Math.Ceiling(duration.TotalMilliseconds);
        long now = NowMilliseconds;
        long start = now - now % milliseconds;
        SharedDnsRateLimitWindow window = slot;

        if (window is null || window.Start != start || window.Generation != current)
        {
            window = new SharedDnsRateLimitWindow(current, start, milliseconds);
            Volatile.Write(ref slot, window);
        }

        if (Volatile.Read(ref window.Total) > limit)
            return false;

        Interlocked.Increment(ref window.Pending);
        return true;
    }
}

/// <summary>
///     A single aligned shared counter window attached to a tracked bucket. Only this window's
///     generation can set its cluster total, and the query path replaces expired windows.
/// </summary>
internal sealed class SharedDnsRateLimitWindow(int generation, long start, long duration)
{
    /// <summary>The connection generation in which this window collected spend.</summary>
    public int Generation { get; } = generation;

    /// <summary>The UTC millisecond boundary used in the shared counter key.</summary>
    public long Start { get; } = start;

    /// <summary>The window length in milliseconds.</summary>
    public long Duration { get; } = duration;

    /// <summary>Locally admitted queries not yet included in a synchronization attempt.</summary>
    public long Pending;

    /// <summary>The latest cluster total the synchroniser received.</summary>
    public long Total;
}
