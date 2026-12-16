using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Common.Valkey;

/// <summary>
///     Uses a single atomic Valkey operation for the increment and first expiry. Bounds the wait
///     so sign-in can use its local budget when a connected server stops answering.
/// </summary>
internal sealed class ValkeyWindowCounter(IValkeyConnection connection = null)
    : IValkeyWindowCounter
{
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromMilliseconds(250);

    private const int MaxPendingCommands = 32;
    private int pendingCommands;

    // The first value and its expiry are one command. Even a restrictive ACL or a command
    // error on the server cannot leave an unbounded set of keys without expiries.
    private const string IncrementScript = """
        if redis.call('SET', KEYS[1], 1, 'PX', ARGV[1], 'NX') then return 1 end
        return redis.call('INCR', KEYS[1])
        """;

    /// <inheritdoc />
    public async Task<long?> IncrementAsync(
        string key,
        TimeSpan window,
        CancellationToken stoppingToken
    )
    {
        stoppingToken.ThrowIfCancellationRequested();
        if (connection?.IsConnected != true)
            return null;

        // A stalled server can have requests from many client networks. Saturation leaves
        // each request subject to its local budget without waiting for a free slot.
        if (Interlocked.Increment(ref pendingCommands) > MaxPendingCommands)
        {
            Interlocked.Decrement(ref pendingCommands);
            return null;
        }

        try
        {
            return await RunCommandAsync(key, window).WaitAsync(ResponseTimeout, stoppingToken);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    // Only completion of the underlying operation releases the slot. A request can time
    // out or be cancelled while the client still has the command in its backlog.
    private async Task<long?> RunCommandAsync(string key, TimeSpan window)
    {
        try
        {
            // A lost reply may already have spent the increment. Retrying would count it twice.
            RedisResult count = await connection.Database.ScriptEvaluateAsync(
                IncrementScript,
                [connection.Key(key)],
                [Math.Max(1, (long)Math.Ceiling(window.TotalMilliseconds))],
                CommandFlags.NoScriptCache | CommandFlags.CommandRetryNever
            );
            return (long)count;
        }
        catch (Exception exception)
            when (exception
                    is RedisException
                        or RedisCommandException
                        or TimeoutException
                        or InvalidOperationException
            )
        {
            return null;
        }
        finally
        {
            Interlocked.Decrement(ref pendingCommands);
        }
    }
}
