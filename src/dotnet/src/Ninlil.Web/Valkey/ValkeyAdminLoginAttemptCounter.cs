using Microsoft.Extensions.Options;
using Ninlil.Common.Valkey;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Identity.RateLimiting;

// Define our namespace.
namespace Ninlil.Web.Valkey;

/// <summary>
///     Shares each sign-in and recovery policy's attempt count across instances. One warning
///     per minute covers all policies and network partitions during a Valkey outage.
/// </summary>
internal sealed class ValkeyAdminLoginAttemptCounter(
    IValkeyWindowCounter counter,
    IOptions<AdminLoginRateLimitOptions> options,
    ILogger<ValkeyAdminLoginAttemptCounter> logger
) : IAdminLoginAttemptCounter
{
    private long nextWarning;

    /// <inheritdoc />
    public async ValueTask<long?> CountAttemptAsync(
        string policyName,
        string partitionKey,
        CancellationToken stoppingToken
    )
    {
        long? count = await counter.IncrementAsync(
            $"rl:login:{policyName}:{partitionKey}",
            options.Value.Window,
            stoppingToken
        );
        if (count is null)
        {
            long now = Environment.TickCount64;
            long expected = Volatile.Read(ref nextWarning);
            if (
                now >= expected
                && Interlocked.CompareExchange(ref nextWarning, now + 60_000, expected) == expected
            )
                logger.LogWarning(
                    "The shared sign-in rate limit is unavailable. This node is enforcing its local limit."
                );
        }
        return count;
    }
}
