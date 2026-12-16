using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Common.Valkey;
using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Dns.Server.RateLimiting;

/// <summary>
///     Flushes locally admitted DNS queries to expiring Valkey counters and publishes the
///     resulting cluster totals to the limiter. The query path performs no network calls.
/// </summary>
internal sealed class ValkeyRateLimitSynchroniser(
    TokenBucketDnsRateLimiter limiter,
    SharedDnsRateLimitState shared,
    IOptions<DnsRateLimitOptions> options,
    ILogger<ValkeyRateLimitSynchroniser> logger,
    IValkeyConnection connection = null
) : BackgroundService
{
    /// <summary>The period between shared counter samples.</summary>
    internal static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ExchangeTimeout = TimeSpan.FromMilliseconds(250);
    private bool failed;
    private const int ConcurrentCommands = 64;

    // Create a counter with its expiry in one command. INCRBY preserves that TTL, so a
    // partial script failure cannot leave an unbounded lifetime on a new counter.
    private const string IncrementWithExpiry = """
        local current = redis.call('GET', KEYS[1])
        if ARGV[1] == '0' then
            return tonumber(current) or 0
        end
        if current then
            return redis.call('INCRBY', KEYS[1], ARGV[1])
        end
        redis.call('SET', KEYS[1], ARGV[1], 'PX', ARGV[2])
        return tonumber(ARGV[1])
        """;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enable || connection is null)
            return;

        using PeriodicTimer timer = new(SampleInterval);

        try
        {
            // IP budgets reset each second. Subnet windows are longer, so they can
            // share every other sample without a second periodic scan of both tables.
            bool includeSubnets = true;
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await SynchroniseAsync(includeSubnets, stoppingToken);
                includeSubnets = !includeSubnets;
            }
        }
        finally
        {
            shared.FallBackToLocal();
        }
    }

    /// <summary>Flushes one sample and reads back the totals. Only the worker calls this in a running host.</summary>
    /// <param name="includeSubnets">Whether this sample includes the longer subnet windows.</param>
    /// <param name="stoppingToken">Cancels a sample when the host stops.</param>
    internal async Task SynchroniseAsync(bool includeSubnets, CancellationToken stoppingToken)
    {
        if (connection?.IsConnected != true)
        {
            shared.FallBackToLocal();
            return;
        }

        try
        {
            int generation = shared.BeginSynchronisation();
            IDatabase database = connection.Database;
            if (await FlushAsync(database, generation, includeSubnets, stoppingToken))
                failed = false;
        }
        catch (Exception exception)
            when (exception
                    is RedisCommandException
                        or RedisException
                        or TimeoutException
                        or InvalidOperationException
            )
        {
            shared.FallBackToLocal();
            if (!failed)
                logger.LogWarning(
                    "Valkey DNS rate limit synchronisation failed. DNS rate limits are local."
                );
            failed = true;
        }
    }

    private async Task<bool> FlushAsync(
        IDatabase database,
        int generation,
        bool includeSubnets,
        CancellationToken stoppingToken
    )
    {
        List<Task> batch = new(ConcurrentCommands);
        bool sent = false;
        foreach (
            (string suffix, SharedDnsRateLimitWindow window) in ActiveWindows(
                generation,
                includeSubnets
            )
        )
        {
            if (stoppingToken.IsCancellationRequested)
                break;

            // The counter is not retried after an ambiguous network failure. Valkey may
            // have committed the increment before the acknowledgement was lost.
            long delta = Interlocked.Exchange(ref window.Pending, 0);
            long remaining = window.Start + window.Duration - shared.NowMilliseconds;
            if (remaining <= 0)
                continue;

            // A short grace covers commands sent just before a boundary by peers whose
            // clocks differ slightly. Old keys cannot contribute to the next window.
            long ttl = remaining + (long)ExchangeTimeout.TotalMilliseconds;
            batch.Add(FlushWindowAsync(database, connection.Key(suffix), window, delta, ttl));
            sent = true;
            if (batch.Count == ConcurrentCommands)
            {
                await WaitForBatchAsync(batch, stoppingToken);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
            await WaitForBatchAsync(batch, stoppingToken);
        return sent;
    }

    private async Task WaitForBatchAsync(List<Task> batch, CancellationToken stoppingToken)
    {
        Task completed = Task.WhenAll(batch);
        try
        {
            await completed.WaitAsync(ExchangeTimeout, stoppingToken);
        }
        catch (TimeoutException) when (!completed.IsCompleted)
        {
            // A slow or unresponsive store cannot prolong cluster denials. Wait for the
            // client's outstanding calls to finish before issuing more commands.
            shared.FallBackToLocal();
            await completed.WaitAsync(stoppingToken);
            throw;
        }
    }

    private static async Task FlushWindowAsync(
        IDatabase database,
        RedisKey key,
        SharedDnsRateLimitWindow window,
        long delta,
        long ttl
    )
    {
        // Reading the same active window after local spend is flushed lets this node see
        // increments from peers that publish later. A read does not extend the expiry.
        RedisResult result = await database.ScriptEvaluateAsync(
            IncrementWithExpiry,
            [key],
            [delta, ttl]
        );
        Volatile.Write(ref window.Total, (long)result);
    }

    private IEnumerable<(string Suffix, SharedDnsRateLimitWindow Window)> ActiveWindows(
        int generation,
        bool includeSubnets
    )
    {
        long now = shared.NowMilliseconds;
        foreach ((IPAddress address, TokenBucketDnsRateLimiter.Bucket bucket) in limiter.Buckets)
        {
            SharedDnsRateLimitWindow window = Volatile.Read(ref bucket.SharedWindow);
            if (IsActive(window, generation, now))
                yield return (
                    FormattableString.Invariant($"rl:ip:{address}:{window.Start}"),
                    window
                );
        }

        if (!includeSubnets)
            yield break;

        DnsRateLimitOptions settings = options.Value;
        foreach (
            (
                IPAddress address,
                TokenBucketDnsRateLimiter.SubnetWindow bucket
            ) in limiter.SubnetWindows
        )
        {
            byte prefix =
                address.AddressFamily == AddressFamily.InterNetworkV6
                    ? settings.SubnetPrefixLengthIPv6
                    : settings.SubnetPrefixLengthIPv4;
            SharedDnsRateLimitWindow udp = Volatile.Read(ref bucket.SharedUdpWindow);
            if (IsActive(udp, generation, now))
                yield return (
                    FormattableString.Invariant(
                        $"rl:subnet:udp:{address}/{prefix}:{udp.Duration}:{udp.Start}"
                    ),
                    udp
                );

            SharedDnsRateLimitWindow tcp = Volatile.Read(ref bucket.SharedTcpWindow);
            if (IsActive(tcp, generation, now))
                yield return (
                    FormattableString.Invariant(
                        $"rl:subnet:tcp:{address}/{prefix}:{tcp.Duration}:{tcp.Start}"
                    ),
                    tcp
                );
        }
    }

    private static bool IsActive(SharedDnsRateLimitWindow window, int generation, long now) =>
        window is not null
        && window.Generation == generation
        && window.Start <= now
        && window.Start + window.Duration > now;
}
