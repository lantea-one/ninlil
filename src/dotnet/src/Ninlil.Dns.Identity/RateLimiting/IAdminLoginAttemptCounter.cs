// Define our namespace.
namespace Ninlil.Dns.Identity.RateLimiting;

/// <summary>
///     Counts attempts from locally admitted sign-in and recovery requests across instances.
///     A missing count lets the caller use its local fixed-window decision.
/// </summary>
public interface IAdminLoginAttemptCounter
{
    /// <summary>Increments this policy's network and Unix-epoch window partition and returns its total.</summary>
    /// <param name="policyName">The endpoint's named rate-limit policy.</param>
    /// <param name="partitionKey">The normalized client network followed by a colon and the window index.</param>
    /// <param name="stoppingToken">Cancels the request.</param>
    ValueTask<long?> CountAttemptAsync(
        string policyName,
        string partitionKey,
        CancellationToken stoppingToken
    );
}
