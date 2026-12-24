using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Web.Hubs;

/// <summary>
///     This class connects the Server.Core event bus to <see cref="DnsEventsHub" />: it
///     subscribes (<see cref="IDnsServerEventSubscriber{TEvent}" />) to each event type the hub
///     carries and forwards each event unchanged to the connected clients whose user holds the
///     permission that event type requires (see <see cref="DnsEventsHub" />). It implements
///     <see cref="IDnsServerRemoteEventSubscriber" /> so the broker can carry peer events.
///     With the Valkey backplane, <see cref="ValkeyFeedRelay" /> subscribes in its place and
///     routes both local and peer events through these queues, ignoring broker copies.
///     <para>
///         <strong>The dispatcher never waits on a viewer.</strong>
///         <see cref="DnsServerEventDispatcher" /> delivers events one at a time, and a SignalR
///         group send completes only when every connection in the group has accepted the message.
///         A client can keep sending pings while it stops reading. Its group send can then wait
///         until the hub closes the connection at access-token expiry or the transport disconnects.
///         Each <c>HandleAsync</c> only writes to a bounded in-memory queue and
///         returns. This class is also a <see cref="BackgroundService" />: its sender loops read
///         the queues and do the sends, and they stop with the host.
///     </para>
///     <para>
///         There is one queue and one sender loop per permission group, so a stuck query viewer
///         cannot hold back zone or cache events. A queue holds <see cref="QueueCapacity" />
///         events (fixed, so memory is bounded per process and not per query) and drops the
///         <em>oldest</em> event when full. The feed is a live view of recent activity, not a
///         history, so the newest events are the ones worth showing, and a viewer who falls
///         behind skips ahead instead of replaying stale events. Order within a group is kept. A
///         stuck viewer still delays the other viewers of its own group; the dispatcher and the
///         other groups are isolated from it.
///     </para>
///     <para>
///         Drops are counted (<see cref="DroppedCount" />) and reported as one warning per
///         minute, the way <see cref="DnsServerEventPublisher" /> reports its own drops.
///         Query and cache events go to their permission groups. The zone sender limits
///         each delivery to local connections with access to the event's zone.
///     </para>
/// </summary>
/// <param name="hubContext">The hub context events are broadcast through.</param>
/// <param name="logger">The logger drops and failed sends are reported to.</param>
/// <param name="zoneRecipients">Resolves the authorized recipients of each zone event.</param>
/// <param name="queueCapacity">
///     How many events each permission group's queue holds. The default is
///     <see cref="QueueCapacity" />; tests pass a small value to reach the bound.
/// </param>
public sealed class DnsEventsHubBroadcaster(
    IHubContext<DnsEventsHub> hubContext,
    ILogger<DnsEventsHubBroadcaster> logger,
    ZoneEventRecipients zoneRecipients,
    int queueCapacity = DnsEventsHubBroadcaster.QueueCapacity
) : BackgroundService, IDnsServerRemoteEventSubscriber, IDnsServerEventSubscriber<IDnsServerEvent>
{
    /// <summary>
    ///     Each permission group buffers up to 2,000 events. At 2,000 to 4,000 queries per
    ///     second, one received event and one answered event per query fill the query group's
    ///     queue in a quarter to half a second if its sender stalls.
    /// </summary>
    public const int QueueCapacity = 2_000;

    /// <summary>
    ///     This field is the shortest time between two warnings of the same kind.
    /// </summary>
    private static readonly TimeSpan WarningInterval = TimeSpan.FromMinutes(1);

    private Dictionary<string, Channel<FeedMessage>> _queuesByPermission;
    private long _dropped;
    private long _droppedSinceLastWarning;
    private long _lastDropWarningTicks;
    private long _failedSinceLastWarning;
    private long _lastFailureWarningTicks;
    private Exception _lastFailure;

    /// <summary>
    ///     This property contains how many events have been dropped from the queues because a
    ///     viewer fell behind, since the process started.
    /// </summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>
    ///     This property contains one bounded queue per permission group, created on first use. The drop
    ///     callback runs on the thread that writes and is the only place a drop
    ///     is visible.
    /// </summary>
    private Dictionary<string, Channel<FeedMessage>> Queues =>
        LazyInitializer.EnsureInitialized(ref _queuesByPermission, CreateQueues);

    /// <inheritdoc />
    public ValueTask HandleAsync(IDnsServerEvent domainEvent, CancellationToken stoppingToken)
    {
        Enqueue(domainEvent);
        return ValueTask.CompletedTask;
    }

    /// <summary>
    ///     Selects the group and client method locally. Even a backplane message cannot supply
    ///     a group, choose a method or address an individual connection.
    /// </summary>
    internal void Enqueue(IDnsServerEvent domainEvent)
    {
        switch (domainEvent)
        {
            case DnsQueryReceivedEvent:
                Enqueue("DnsQueryReceived", DnsEventsHub.QueryEventsPermission, domainEvent);
                break;
            case DnsQueryAnsweredEvent:
                Enqueue("DnsQueryAnswered", DnsEventsHub.QueryEventsPermission, domainEvent);
                break;
            case DnsZoneChangedEvent:
                Enqueue("DnsZoneChanged", DnsEventsHub.ZoneEventsPermission, domainEvent);
                break;
            case DnsCacheEvictedEvent:
                Enqueue("DnsCacheEvicted", DnsEventsHub.CacheEventsPermission, domainEvent);
                break;
        }
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // One loop per permission group; each stays inside its own try, so no loop ends with an
        // unobserved exception and shutdown ends them all through stoppingToken.
        await Task.WhenAll(
            Queues.Select(queue => SendLoopAsync(queue.Key, queue.Value.Reader, stoppingToken))
        );
    }

    /// <summary>
    ///     This method puts one event on the queue of <paramref name="permission" />'s group and
    ///     returns at once. It never waits: when the queue is full the oldest event is dropped.
    /// </summary>
    private void Enqueue(string methodName, string permission, IDnsServerEvent domainEvent)
    {
        Queues[permission].Writer.TryWrite(new FeedMessage(methodName, domainEvent));
    }

    private Dictionary<string, Channel<FeedMessage>> CreateQueues() =>
        DnsEventsHub.BroadcastPermissions.ToDictionary(
            permission => permission,
            _ =>
                Channel.CreateBounded<FeedMessage>(
                    new BoundedChannelOptions(queueCapacity)
                    {
                        SingleReader = true,
                        SingleWriter = false,
                        FullMode = BoundedChannelFullMode.DropOldest,
                    },
                    _ =>
                    {
                        Interlocked.Increment(ref _dropped);
                        Interlocked.Increment(ref _droppedSinceLastWarning);
                        ReportDrops();
                    }
                )
        );

    /// <summary>
    ///     This method sends the events from one permission queue in order. Zone events use
    ///     per-message recipients because each viewer can have a different scope.
    /// </summary>
    private async Task SendLoopAsync(
        string permission,
        ChannelReader<FeedMessage> reader,
        CancellationToken stoppingToken
    )
    {
        IClientProxy group =
            permission == DnsEventsHub.ZoneEventsPermission
                ? null
                : hubContext.Clients.Group(DnsEventsHub.GroupName(permission));

        try
        {
            await foreach (FeedMessage message in reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    if (message.Event is DnsZoneChangedEvent zone)
                    {
                        IReadOnlyList<string> recipients = await zoneRecipients.FindAsync(
                            zone.ZoneId,
                            stoppingToken
                        );
                        if (recipients.Count > 0)
                            await hubContext
                                .Clients.Clients(recipients)
                                .SendAsync(message.MethodName, message.Event, stoppingToken);
                    }
                    else
                    {
                        await group.SendAsync(message.MethodName, message.Event, stoppingToken);
                    }
                }
                catch (Exception) when (stoppingToken.IsCancellationRequested)
                {
                    // Closing the transport during shutdown can end an in-flight send with an I/O error.
                    return;
                }
                catch (Exception exception)
                {
                    // One failed send (for example a payload that cannot be serialized) must not
                    // end the loop. Failures are summed into one warning per minute so a bad
                    // payload at query rate cannot flood the log.
                    Volatile.Write(ref _lastFailure, exception);
                    Interlocked.Increment(ref _failedSinceLastWarning);
                    ReportFailures();
                }

                ReportDrops();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    // The writer (dispatcher) and the sender loops both call this, so the warning window is taken
    // with a compare-exchange: only the caller that moves the last-warning time reports, and the
    // count is read and zeroed in one step. A last-warning time of 0 means "never warned".
    private void ReportDrops()
    {
        if (
            Interlocked.Read(ref _droppedSinceLastWarning) == 0
            || !TryTakeWindow(ref _lastDropWarningTicks)
        )
            return;

        long count = Interlocked.Exchange(ref _droppedSinceLastWarning, 0);

        if (count > 0)
            logger.LogWarning(
                "The live-activity feed skipped {DroppedCount} events because a viewer is not reading fast enough; the oldest events are dropped and the event dispatcher is not slowed.",
                count
            );
    }

    private void ReportFailures()
    {
        if (!TryTakeWindow(ref _lastFailureWarningTicks))
            return;

        long count = Interlocked.Exchange(ref _failedSinceLastWarning, 0);

        if (count > 0)
            logger.LogWarning(
                Volatile.Read(ref _lastFailure),
                "{FailedCount} live-activity feed sends failed; the last error is shown.",
                count
            );
    }

    private static bool TryTakeWindow(ref long lastWarningTicks)
    {
        long now = Environment.TickCount64;
        long last = Interlocked.Read(ref lastWarningTicks);

        if (last != 0 && now - last < WarningInterval.TotalMilliseconds)
            return false;

        // TickCount64 can in theory be 0; store 1 so the value never reads as "never warned".
        return Interlocked.CompareExchange(ref lastWarningTicks, now == 0 ? 1 : now, last) == last;
    }

    /// <summary>
    ///     This record is one queued feed event: the client method to call and the event to send.
    /// </summary>
    /// <param name="MethodName">The client method name, such as <c>DnsQueryAnswered</c>.</param>
    /// <param name="Event">The event, sent unchanged.</param>
    private readonly record struct FeedMessage(string MethodName, object Event);
}
