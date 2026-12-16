// Define our namespace.
namespace Ninlil.Common.Valkey;

/// <summary>Increments an expiring counter in the configured Valkey namespace.</summary>
public interface IValkeyWindowCounter
{
    /// <summary>Returns the new total, or null when the shared counter is unavailable.</summary>
    /// <param name="key">The key within this deployment's namespace, including its window index.</param>
    /// <param name="window">How long to retain a counter after its first increment.</param>
    /// <param name="stoppingToken">Cancels waiting for the count.</param>
    Task<long?> IncrementAsync(string key, TimeSpan window, CancellationToken stoppingToken);
}
