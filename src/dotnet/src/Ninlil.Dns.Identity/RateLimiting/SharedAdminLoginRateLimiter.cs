using System.Globalization;
using System.Threading.RateLimiting;

// Define our namespace.
namespace Ninlil.Dns.Identity.RateLimiting;

/// <summary>
///     Spends one local permit before consulting the cluster budget for the same policy and client
///     network. The partitioned limiter maintains and evicts its local fixed window as usual.
/// </summary>
internal sealed class SharedAdminLoginRateLimiter(
    FixedWindowRateLimiterOptions options,
    IAdminLoginAttemptCounter counter,
    TimeProvider clock,
    string policyName,
    string network
) : ReplenishingRateLimiter
{
    private readonly FixedWindowRateLimiter local = new(options);

    /// <inheritdoc />
    public override TimeSpan? IdleDuration => local.IdleDuration;

    /// <inheritdoc />
    public override bool IsAutoReplenishing => local.IsAutoReplenishing;

    /// <inheritdoc />
    public override TimeSpan ReplenishmentPeriod => local.ReplenishmentPeriod;

    /// <inheritdoc />
    public override bool TryReplenish() => local.TryReplenish();

    /// <inheritdoc />
    public override RateLimiterStatistics GetStatistics() => local.GetStatistics();

    /// <inheritdoc />
    protected override RateLimitLease AttemptAcquireCore(int permitCount) =>
        // The middleware takes its asynchronous path after this probe fails. Spending either
        // budget here would charge a rejected attempt twice and block the request thread on I/O.
        permitCount == 0
            ? local.AttemptAcquire(0)
            : SharedLimitLease.AsyncRequired;

    /// <inheritdoc />
    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(
        int permitCount,
        CancellationToken stoppingToken
    )
    {
        RateLimitLease lease = local.AttemptAcquire(permitCount);
        if (!lease.IsAcquired || permitCount == 0)
            return lease;

        // The endpoint middleware requests one permit per request. Stamp the key and calculate
        // Retry-After from the same instant so a Valkey response near a boundary stays consistent.
        long ticks = (clock.GetUtcNow() - DateTimeOffset.UnixEpoch).Ticks;
        long index = ticks / options.Window.Ticks;
        TimeSpan remaining = TimeSpan.FromTicks(
            options.Window.Ticks - ticks % options.Window.Ticks
        );
        long started = clock.GetTimestamp();
        string partitionKey = string.Concat(
            network,
            ":",
            index.ToString(CultureInfo.InvariantCulture)
        );
        long? count;
        try
        {
            count = await counter.CountAttemptAsync(policyName, partitionKey, stoppingToken);
        }
        catch
        {
            lease.Dispose();
            throw;
        }

        if (count is null || count <= options.PermitLimit)
            return lease;

        lease.Dispose();
        remaining -= clock.GetElapsedTime(started);
        return new SharedLimitLease(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
            local.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
///     A denied cluster lease with the time left in its epoch-aligned window. The middleware's
///     synchronous probe can use the same empty lease for every request.
/// </summary>
internal sealed class SharedLimitLease(TimeSpan? retryAfter) : RateLimitLease
{
    /// <summary>The probe has no retry metadata because the asynchronous check follows immediately.</summary>
    internal static readonly SharedLimitLease AsyncRequired = new(null);

    /// <inheritdoc />
    public override bool IsAcquired => false;

    /// <inheritdoc />
    public override IEnumerable<string> MetadataNames =>
        retryAfter.HasValue ? [MetadataName.RetryAfter.Name] : [];

    /// <inheritdoc />
    public override bool TryGetMetadata(string metadataName, out object metadata)
    {
        metadata = metadataName == MetadataName.RetryAfter.Name ? retryAfter : null;
        return metadata is not null;
    }
}
