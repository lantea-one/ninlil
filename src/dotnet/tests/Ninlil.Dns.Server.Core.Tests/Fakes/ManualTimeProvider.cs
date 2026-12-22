// Define our namespace.
namespace Ninlil.Dns.Server.Core.Tests.Fakes;

/// <summary>
///     This class is a clock a test moves by hand, so TTL expiry and decrement can be asserted
///     exactly and without sleeping.
/// </summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>
    ///     Returns the fixture time independent of the wall clock.
    /// </summary>
    public override DateTimeOffset GetUtcNow() => _now;

    /// <summary>
    ///     Moves the clock by the requested amount so a TTL test need not wait for real time.
    /// </summary>
    public void Advance(TimeSpan by) => _now += by;
}
