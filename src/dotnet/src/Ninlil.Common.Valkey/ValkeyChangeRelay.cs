using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Common.Valkey;

/// <summary>
///     Relays cache invalidations between Ninlil instances through Valkey pub/sub.
///     Subclasses enqueue local changes and apply received changes without publishing them again.
/// </summary>
public abstract class ValkeyChangeRelay : BackgroundService
{
    private const int MessageVersion = 1;
    private const int MaxPayloadBytes = 8192;
    private const int QueueCapacity = 256;
    private const int MaxTypesPerChange = 128;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly IValkeyConnection connection;
    private readonly Guid origin;
    private readonly ILogger logger;
    private readonly RedisChannel channel;
    private readonly Dictionary<string, Type> knownTypes;

    // Producers use TryWrite so a full queue cannot delay commits. Peer caches keep their TTLs.
    private readonly Channel<WorkItem> pending = Channel.CreateBounded<WorkItem>(
        new BoundedChannelOptions(QueueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        }
    );

    private volatile bool isSubscribed;

    // Other hosted services can warm caches before the first subscription is ready.
    private int refreshRequired = 1;

    // A key rotation may change no zone or record row. If a send fails or the queue fills,
    // the periodic row comparison cannot always recover it. One request covers the whole gap.
    private int peerRefreshRequired;
    private long lastReconnect;

    /// <summary>
    ///     Creates a relay for one process and its cacheable entity types.
    /// </summary>
    /// <param name="connection">The connection used to subscribe and publish.</param>
    /// <param name="origin">The process identifier used to ignore its own messages.</param>
    /// <param name="knownTypes">Allowed entity types from this version of Ninlil.</param>
    /// <param name="logger">Receives diagnostics without message contents or credentials.</param>
    protected ValkeyChangeRelay(
        IValkeyConnection connection,
        Guid origin,
        IEnumerable<Type> knownTypes,
        ILogger logger
    )
    {
        this.connection = connection;
        this.origin = origin;
        this.logger = logger;
        channel = RedisChannel.Literal(connection.Key("changes"));
        this.knownTypes = knownTypes
            .Distinct()
            .ToDictionary(type => type.FullName, StringComparer.Ordinal);
    }

    /// <summary>Whether the worker has subscribed to changes and caught up after any gap.</summary>
    public bool IsSubscribed => isSubscribed && Volatile.Read(ref refreshRequired) == 0;

    /// <summary>Queues a batch of entity types from a local commit.</summary>
    /// <param name="types">The entity types changed by the commit.</param>
    protected void PublishTypes(IReadOnlyCollection<Type> types)
    {
        if (types.Count == 0)
            return;
        if (
            types.Count > MaxTypesPerChange
            || !pending.Writer.TryWrite(new WorkItem(Types: types.ToArray()))
        )
            RequestPeerRefresh();
    }

    /// <summary>Queues one changed zone from the local event stream.</summary>
    /// <param name="zoneId">The zone that needs to be reloaded on peers.</param>
    protected void PublishZone(Guid zoneId)
    {
        if (zoneId != Guid.Empty && !pending.Writer.TryWrite(new WorkItem(ZoneId: zoneId)))
            RequestPeerRefresh();
    }

    /// <summary>Applies peer invalidations on a path that does not republish them.</summary>
    /// <param name="types">The allowlisted entity types that changed.</param>
    /// <param name="zoneIds">Zones that need to be reloaded.</param>
    /// <param name="stoppingToken">Cancels the refresh when the host stops.</param>
    protected abstract Task ApplyAsync(
        IReadOnlyCollection<Type> types,
        IReadOnlyCollection<Guid> zoneIds,
        CancellationToken stoppingToken
    );

    /// <summary>Refreshes all subscribed caches after messages may have been missed.</summary>
    /// <param name="stoppingToken">Cancels the refresh when the host stops.</param>
    protected abstract Task RefreshAllAsync(CancellationToken stoppingToken);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ISubscriber subscriber = null;
        connection.Reconnected += OnReconnected;
        using PeriodicTimer poll = new(PollInterval);

        try
        {
            do
            {
                stoppingToken.ThrowIfCancellationRequested();

                if (subscriber is null && connection.IsConnected)
                {
                    subscriber = await SubscribeAsync(stoppingToken);
                    if (subscriber is null)
                        await Task.Delay(RetryDelay, stoppingToken);
                }

                await CheckSubscriptionAsync(subscriber, stoppingToken);

                for (
                    int i = 0;
                    i < QueueCapacity
                        && !stoppingToken.IsCancellationRequested
                        && pending.Reader.TryRead(out WorkItem work);
                    i++
                )
                {
                    if (work.Types is null && work.ZoneId == Guid.Empty)
                        await ReceiveAsync(work.Message, stoppingToken);
                    else if (!connection.IsConnected)
                        RequestPeerRefresh();
                    else if (Volatile.Read(ref peerRefreshRequired) == 0)
                        await SendAsync(work, stoppingToken);
                }

                if (connection.IsConnected && Interlocked.Exchange(ref peerRefreshRequired, 0) != 0)
                {
                    if (
                        !await PublishAsync(
                            new ChangeMessage(MessageVersion, origin, [], [], true),
                            stoppingToken
                        )
                    )
                        await Task.Delay(RetryDelay, stoppingToken);
                }
            } while (await poll.WaitForNextTickAsync(stoppingToken));
        }
        finally
        {
            isSubscribed = false;
            connection.Reconnected -= OnReconnected;
            pending.Writer.TryComplete();

            if (subscriber is not null)
                await UnsubscribeAsync(subscriber);
        }
    }

    private async Task CheckSubscriptionAsync(
        ISubscriber subscriber,
        CancellationToken stoppingToken
    )
    {
        if (!HasActiveSubscription(subscriber))
        {
            isSubscribed = false;
            RequireRefresh();
            return;
        }

        if (Volatile.Read(ref refreshRequired) != 0)
        {
            isSubscribed = false;

            // RESP2 can restore the command and subscription sockets in separate callbacks.
            // Wait for them to settle before reloading every cache.
            if (Stopwatch.GetElapsedTime(Volatile.Read(ref lastReconnect)) < PollInterval)
                return;

            Interlocked.Exchange(ref refreshRequired, 0);
            if (!await RefreshAfterGapAsync(stoppingToken))
            {
                RequireRefresh();
                await Task.Delay(RetryDelay, stoppingToken);
                return;
            }
        }

        isSubscribed = HasActiveSubscription(subscriber);
        if (!isSubscribed)
            RequireRefresh();
    }

    private bool HasActiveSubscription(ISubscriber subscriber)
    {
        try
        {
            // The client resubscribes the same handler automatically. A healthy command
            // connection alone does not guarantee an active subscription when using RESP2.
            return connection.IsConnected
                && subscriber?.SubscribedEndpoint(channel) is not null
                && subscriber.IsConnected(channel);
        }
        catch (Exception exception) when (IsConnectionError(exception))
        {
            return false;
        }
    }

    private async Task<ISubscriber> SubscribeAsync(CancellationToken stoppingToken)
    {
        ISubscriber subscriber = null;
        bool subscribed = false;
        try
        {
            subscriber = connection.Subscriber;
            await subscriber.SubscribeAsync(channel, OnMessage).WaitAsync(stoppingToken);
            subscribed = true;
            return subscriber;
        }
        catch (Exception exception) when (IsConnectionError(exception))
        {
            logger.LogWarning("Valkey cache invalidation could not subscribe to changes.");
            return null;
        }
        finally
        {
            // A failed request can still leave a local handler that the client may retry.
            if (!subscribed && subscriber is not null)
                await UnsubscribeAsync(subscriber);
        }
    }

    private async Task UnsubscribeAsync(ISubscriber subscriber)
    {
        try
        {
            // Remove the handler even when a disconnected server cannot acknowledge it.
            await subscriber.UnsubscribeAsync(channel, OnMessage, CommandFlags.FireAndForget);
        }
        catch (Exception exception) when (IsConnectionError(exception))
        {
            logger.LogDebug("Valkey cache invalidation could not unsubscribe from changes.");
        }
    }

    private void OnMessage(RedisChannel _, RedisValue value)
    {
        if (
            value.HasValue
            && value.Length() <= MaxPayloadBytes
            && !pending.Writer.TryWrite(new WorkItem(Message: value))
        )
            RequireRefresh();
    }

    private void OnReconnected(object sender, EventArgs args)
    {
        Volatile.Write(ref lastReconnect, Stopwatch.GetTimestamp());
        RequireRefresh();
    }

    private void RequestPeerRefresh() => Interlocked.Exchange(ref peerRefreshRequired, 1);

    private void RequireRefresh() => Interlocked.Exchange(ref refreshRequired, 1);

    private async Task<bool> RefreshAfterGapAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RefreshAllAsync(stoppingToken);
            return true;
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException
                || !stoppingToken.IsCancellationRequested
            )
        {
            logger.LogWarning("Valkey cache invalidation could not refresh caches after a gap.");
            return false;
        }
    }

    private async Task ReceiveAsync(RedisValue value, CancellationToken stoppingToken)
    {
        ChangeMessage message;
        try
        {
            ReadOnlyMemory<byte> payload = value;
            message = JsonSerializer.Deserialize<ChangeMessage>(payload.Span);
        }
        catch (JsonException)
        {
            return;
        }

        if (
            message is null
            || message.Version != MessageVersion
            || message.Origin == Guid.Empty
            || message.Origin == origin
        )
            return;

        if (message.RefreshAll)
        {
            RequireRefresh();
            return;
        }

        HashSet<Type> types = new();
        foreach (string name in message.Types ?? [])
        {
            if (name is not null && knownTypes.TryGetValue(name, out Type type))
                types.Add(type);
        }

        Guid[] zoneIds = (message.ZoneIds ?? []).Where(id => id != Guid.Empty).Distinct().ToArray();
        if (types.Count == 0 && zoneIds.Length == 0)
            return;

        try
        {
            await ApplyAsync(types, zoneIds, stoppingToken);
        }
        catch (Exception exception)
            when (exception is not OperationCanceledException
                || !stoppingToken.IsCancellationRequested
            )
        {
            RequireRefresh();
            logger.LogWarning("Valkey cache invalidation could not apply a peer change.");
        }
    }

    private async Task SendAsync(WorkItem work, CancellationToken stoppingToken)
    {
        string[] types = (work.Types ?? [])
            .Select(type => type?.FullName)
            .Where(name => name is not null && knownTypes.ContainsKey(name))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Guid[] zoneIds = work.ZoneId == Guid.Empty ? [] : [work.ZoneId];

        if (types.Length == 0 && zoneIds.Length == 0)
            return;

        await PublishAsync(
            new ChangeMessage(MessageVersion, origin, types, zoneIds),
            stoppingToken
        );
    }

    private async Task<bool> PublishAsync(ChangeMessage message, CancellationToken stoppingToken)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message);
        if (payload.Length > MaxPayloadBytes)
        {
            RequestPeerRefresh();
            return false;
        }

        try
        {
            await connection.Subscriber.PublishAsync(channel, payload).WaitAsync(stoppingToken);
            return true;
        }
        catch (Exception exception) when (IsConnectionError(exception))
        {
            RequestPeerRefresh();
            logger.LogWarning("Valkey cache invalidation could not publish a change.");
            return false;
        }
    }

    private static bool IsConnectionError(Exception exception) =>
        exception is RedisException or TimeoutException or InvalidOperationException;

    /// <summary>A bounded queue item carrying either a peer message or a local change.</summary>
    private readonly record struct WorkItem(
        RedisValue Message = default,
        Type[] Types = null,
        Guid ZoneId = default
    );

    /// <summary>The versioned payload shared by peers on the changes channel.</summary>
    private sealed record ChangeMessage(
        [property: JsonPropertyName("v")] int Version,
        [property: JsonPropertyName("origin")] Guid Origin,
        [property: JsonPropertyName("types")] string[] Types,
        [property: JsonPropertyName("zoneIds")] Guid[] ZoneIds,
        [property:
            JsonPropertyName("refreshAll"),
            JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)
        ]
            bool RefreshAll = false
    );
}
