using System.Text.Json;
using System.Threading.Channels;
using Ninlil.Common.Valkey;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Events.Broker;
using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Web.Hubs;

/// <summary>
///     Shares live events between SignalR hosts. This subscriber deliberately omits
///     <see cref="IDnsServerRemoteEventSubscriber" /> so the dispatcher ignores broker copies.
///     Only typed events cross Valkey. Local SignalR groups enforce permissions and the
///     broadcaster bounds slow viewers' queues even for events received from a peer.
/// </summary>
internal sealed class ValkeyFeedRelay(
    IValkeyConnection connection,
    DnsServerEventPublisher publisher,
    DnsEventsHubBroadcaster broadcaster,
    ILogger<ValkeyFeedRelay> logger
) : BackgroundService, IDnsServerEventSubscriber<IDnsServerEvent>
{
    private const int MaxMessageBytes = 16384;
    private readonly RedisChannel channel = RedisChannel.Literal(connection.Key("signalr"));
    private readonly Channel<IDnsServerEvent> outgoing = Channel.CreateBounded<IDnsServerEvent>(
        new BoundedChannelOptions(DnsEventsHubBroadcaster.QueueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest,
        }
    );

    /// <inheritdoc />
    public ValueTask HandleAsync(IDnsServerEvent domainEvent, CancellationToken stoppingToken)
    {
        if (connection.IsConnected)
            outgoing.Writer.TryWrite(domainEvent);
        return broadcaster.HandleAsync(domainEvent, stoppingToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!connection.IsConnected)
            {
                await Task.Delay(100, stoppingToken);
                continue;
            }

            ISubscriber subscriber = connection.Subscriber;
            try
            {
                // StackExchange.Redis restores this handler after reconnect. A callback keeps
                // viewer writes off the subscription path and avoids an unbounded message queue.
                await subscriber.SubscribeAsync(channel, Receive).WaitAsync(stoppingToken);
                await PublishAsync(subscriber, stoppingToken);
            }
            catch (Exception exception) when (IsUnavailable(exception))
            {
                logger.LogWarning("The Valkey live feed cannot subscribe. It will retry shortly.");
            }
            finally
            {
                // A subscription can register the local handler even if the server never replies.
                try
                {
                    await subscriber.UnsubscribeAsync(channel, Receive, CommandFlags.FireAndForget);
                }
                catch (Exception exception) when (IsUnavailable(exception))
                {
                    logger.LogDebug("The Valkey live feed could not unsubscribe.");
                }
            }

            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task PublishAsync(ISubscriber subscriber, CancellationToken stoppingToken)
    {
        // Pipeline a small batch at query rate without letting a slow server accumulate
        // an unlimited number of pending publishes. A lost acknowledgement is never retried.
        List<Task> batch = new(32);
        while (await outgoing.Reader.WaitToReadAsync(stoppingToken))
        {
            batch.Clear();
            try
            {
                while (batch.Count < 32 && outgoing.Reader.TryRead(out IDnsServerEvent item))
                {
                    if (!connection.IsConnected)
                        continue;
                    var envelope = DnsServerEventEnvelopeCodec.Encode(item, publisher.InstanceId);
                    batch.Add(
                        subscriber.PublishAsync(
                            channel,
                            JsonSerializer.SerializeToUtf8Bytes(envelope)
                        )
                    );
                }

                await Task.WhenAll(batch).WaitAsync(stoppingToken);
            }
            catch (Exception exception)
                when (IsUnavailable(exception) || exception is JsonException)
            {
                logger.LogDebug("The Valkey live feed could not publish a batch.");
            }
        }
    }

    private void Receive(RedisChannel _, RedisValue value)
    {
        if (!value.HasValue || value.Length() > MaxMessageBytes)
            return;

        try
        {
            var envelope = JsonSerializer.Deserialize<DnsServerEventEnvelope>((byte[])value);
            if (
                envelope is null
                || envelope.OriginInstanceId == publisher.InstanceId
                || envelope.EventTypeName
                    is not (
                        "DnsQueryReceived"
                        or "DnsQueryAnswered"
                        or "DnsZoneChanged"
                        or "DnsCacheEvicted"
                    )
                || !DnsServerEventEnvelopeCodec.TryDecode(envelope, out var item)
            )
                return;

            broadcaster.Enqueue(item);
        }
        catch (Exception exception)
            when (exception
                    is JsonException
                        or ArgumentException
                        or FormatException
                        or InvalidOperationException
                        or OverflowException
            )
        {
            logger.LogDebug("The Valkey live feed ignored a malformed event.");
        }
    }

    private static bool IsUnavailable(Exception exception) =>
        exception is RedisException or TimeoutException or InvalidOperationException or IOException;
}
