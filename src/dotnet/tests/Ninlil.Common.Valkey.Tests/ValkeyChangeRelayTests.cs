using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Common.Valkey.Tests;

/// <summary>
///     Exercises the relay on a fake subscription that controls message delivery and connectivity.
/// </summary>
public sealed class ValkeyChangeRelayTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);
    private static readonly Guid Origin = Guid.Parse("a9ab11e6-c9af-4c83-aaaa-62ecbe32cd19");
    private static readonly Guid Peer = Guid.Parse("c4de37d4-1513-4cd0-bca2-bf082b9c057f");

    /// <summary>
    ///     Only foreign, supported messages with entity types from the allowlist or valid zone IDs
    ///     reach the cache callbacks.
    /// </summary>
    [Fact]
    public async Task Receive_IgnoresUnusableChangesAndAppliesKnownPeerChanges()
    {
        FakeConnection connection = new();
        await using TestRelay relay = new(connection);
        using CancellationTokenSource deadline = new(TestTimeout);
        await relay.StartAsync(deadline.Token);
        await WaitForAsync(() => relay.IsSubscribed, deadline.Token);
        string known = typeof(TestRelay).FullName;
        Guid zone = Guid.NewGuid();

        connection.Bus.Deliver(CreateMessage(Origin, [known], [Guid.NewGuid()]));
        connection.Bus.Deliver(CreateMessage(Peer, ["Unknown.Type"], []));
        connection.Bus.Deliver(CreateMessage(Peer, [known], [], version: 2));
        connection.Bus.Deliver(CreateMessage(Guid.Empty, [known], [zone]));
        connection.Bus.Deliver(CreateMessage(Peer, [], [Guid.Empty]));
        connection.Bus.Deliver("{\"v\":1,");
        connection.Bus.Deliver(CreateMessage(Peer, [known, "Unknown.Type", known], [zone, zone]));

        (Type[] types, Guid[] zoneIds) = await relay.Applied.Reader.ReadAsync(deadline.Token);

        Assert.Equal([typeof(TestRelay)], types);
        Assert.Equal([zone], zoneIds);
        Assert.False(relay.Applied.Reader.TryRead(out _));
        Assert.False(connection.Bus.Published.Reader.TryRead(out _));
    }

    /// <summary>
    ///     A temporary database failure while applying an update must not leave signing keys
    ///     stale until the next connection outage.
    /// </summary>
    [Fact]
    public async Task Receive_WhenThePeerReloadFails_RefreshesCachesWithoutAReconnect()
    {
        FakeConnection connection = new();
        await using TestRelay relay = new(connection);
        using CancellationTokenSource deadline = new(TestTimeout);
        await relay.StartAsync(deadline.Token);
        await WaitForAsync(() => relay.IsSubscribed, deadline.Token);
        Assert.False(await relay.Refreshed.Reader.ReadAsync(deadline.Token));

        // A closed destination makes the test subscriber reject the next change.
        relay.Applied.Writer.Complete();
        connection.Bus.Deliver(CreateMessage(Peer, [], [Guid.NewGuid()]));

        Assert.False(await relay.Refreshed.Reader.ReadAsync(deadline.Token));
        Assert.Equal(1, connection.Bus.SubscribeCount);
    }

    /// <summary>
    ///     A host starting while Valkey is down catches up after its first subscription.
    /// </summary>
    [Fact]
    public async Task Connect_InitiallyUnavailable_RefreshesAfterSubscription()
    {
        FakeConnection connection = new() { IsConnected = false };
        await using TestRelay relay = new(connection);
        using CancellationTokenSource deadline = new(TestTimeout);
        await relay.StartAsync(deadline.Token);
        await connection.ConnectionChecked.Task.WaitAsync(deadline.Token);
        connection.Restore();

        await WaitForAsync(() => relay.IsSubscribed, deadline.Token);
        Assert.True(relay.Refreshed.Reader.TryRead(out bool readyDuringRefresh));
        Assert.False(readyDuringRefresh);
        Assert.Equal(1, connection.Bus.SubscribeCount);
    }

    /// <summary>
    ///     A subscription-only outage leaves the command connection up. Recovery refreshes caches
    ///     once after the original handler becomes reachable again.
    /// </summary>
    [Fact]
    public async Task Reconnect_SubscriptionRestored_RefreshesOnceAndKeepsOriginalHandler()
    {
        FakeConnection connection = new();
        await using TestRelay relay = new(connection);
        using CancellationTokenSource deadline = new(TestTimeout);
        await relay.StartAsync(deadline.Token);
        await WaitForAsync(() => relay.IsSubscribed, deadline.Token);
        Assert.False(await relay.Refreshed.Reader.ReadAsync(deadline.Token));
        connection.Bus.SubscriptionOnline = false;
        await WaitForAsync(() => !relay.IsSubscribed, deadline.Token);
        Assert.True(connection.IsConnected);

        connection.SignalRestored();
        connection.SignalRestored();
        connection.Bus.SubscriptionOnline = true;

        await WaitForAsync(() => relay.IsSubscribed, deadline.Token);
        Assert.True(relay.Refreshed.Reader.TryRead(out bool readyDuringRefresh));
        Assert.False(readyDuringRefresh);
        connection.Bus.Deliver(CreateMessage(Peer, [typeof(TestRelay).FullName], []));
        Assert.Equal(
            [typeof(TestRelay)],
            (await relay.Applied.Reader.ReadAsync(deadline.Token)).Types
        );
        Assert.False(relay.Refreshed.Reader.TryRead(out _));

        await relay.StopAsync(deadline.Token);

        Assert.Equal(1, connection.Bus.SubscribeCount);
        Assert.Equal(1, connection.Bus.UnsubscribeCount);
        Assert.False(relay.IsSubscribed);
    }

    /// <summary>
    ///     The worker publishes versioned changes without sending names outside the allowlist.
    /// </summary>
    [Fact]
    public async Task Publish_LocalChanges_UseTheVersionedChangesChannel()
    {
        FakeConnection connection = new();
        await using TestRelay relay = new(connection);
        using CancellationTokenSource deadline = new(TestTimeout);
        await relay.StartAsync(deadline.Token);
        await WaitForAsync(() => relay.IsSubscribed, deadline.Token);
        Guid zone = Guid.NewGuid();

        relay.ChangeTypes([typeof(TestRelay), typeof(string), typeof(TestRelay)]);
        relay.ChangeZone(zone);

        (RedisChannel typeChannel, RedisValue typePayload) =
            await connection.Bus.Published.Reader.ReadAsync(deadline.Token);
        (RedisChannel zoneChannel, RedisValue zonePayload) =
            await connection.Bus.Published.Reader.ReadAsync(deadline.Token);
        Assert.Equal(RedisChannel.Literal("test:changes"), typeChannel);
        Assert.Equal(typeChannel, zoneChannel);
        using JsonDocument types = JsonDocument.Parse((ReadOnlyMemory<byte>)typePayload);
        using JsonDocument zones = JsonDocument.Parse((ReadOnlyMemory<byte>)zonePayload);
        Assert.Equal(1, types.RootElement.GetProperty("v").GetInt32());
        Assert.Equal(Origin, types.RootElement.GetProperty("origin").GetGuid());
        Assert.Equal(
            typeof(TestRelay).FullName,
            Assert.Single(types.RootElement.GetProperty("types").EnumerateArray()).GetString()
        );
        Assert.Equal(
            zone,
            Assert.Single(zones.RootElement.GetProperty("zoneIds").EnumerateArray()).GetGuid()
        );
    }

    /// <summary>
    ///     A burst of zone changes before startup fills the queue. Peers need one catch-up
    ///     request because a dropped key change might have no corresponding record change.
    /// </summary>
    [Fact]
    public async Task Publish_QueueFull_PeersReconcileWithoutEchoingTheRequest()
    {
        FakeConnection writer = new();
        FakeConnection reader = new();
        await using TestRelay sender = new(writer);
        await using TestRelay receiver = new(reader, Peer);
        using CancellationTokenSource deadline = new(TestTimeout);
        for (int i = 0; i < 512; i++)
            sender.ChangeZone(Guid.NewGuid());

        await receiver.StartAsync(deadline.Token);
        await WaitForAsync(() => receiver.IsSubscribed, deadline.Token);
        Assert.False(await receiver.Refreshed.Reader.ReadAsync(deadline.Token));
        await sender.StartAsync(deadline.Token);

        while (true)
        {
            var (_, payload) = await writer.Bus.Published.Reader.ReadAsync(deadline.Token);
            using JsonDocument json = JsonDocument.Parse((ReadOnlyMemory<byte>)payload);
            if (
                !json.RootElement.TryGetProperty("refreshAll", out JsonElement flag)
                || !flag.GetBoolean()
            )
                continue;
            reader.Bus.Deliver(payload);
            break;
        }

        Assert.False(await receiver.Refreshed.Reader.ReadAsync(deadline.Token));
        Assert.False(reader.Bus.Published.Reader.TryRead(out _));
    }

    /// <summary>A stopped relay releases its loop even if Valkey never becomes available.</summary>
    [Fact]
    public async Task Stop_WhileWaitingForConnection_StopsWithoutRegisteringAHandler()
    {
        FakeConnection connection = new() { IsConnected = false };
        await using TestRelay relay = new(connection);
        using CancellationTokenSource deadline = new(TestTimeout);
        await relay.StartAsync(deadline.Token);

        await relay.StopAsync(deadline.Token);

        connection.Restore();
        Assert.Equal(0, connection.Bus.SubscribeCount);
        Assert.False(relay.IsSubscribed);
        Assert.True(relay.ExecuteTask.IsCompleted);
    }

    /// <summary>A cancelled subscribe unregisters the handler even if the server never replies.</summary>
    [Fact]
    public async Task Stop_WithSubscribeInFlight_UnregistersTheHandler()
    {
        FakeConnection connection = new();
        TaskCompletionSource subscribe = new(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Bus.SubscribeResult = subscribe.Task;
        await using TestRelay relay = new(connection);
        using CancellationTokenSource deadline = new(TestTimeout);
        await relay.StartAsync(deadline.Token);
        await WaitForAsync(() => connection.Bus.SubscribeCount == 1, deadline.Token);

        await relay.StopAsync(deadline.Token);
        subscribe.SetResult();

        Assert.Equal(1, connection.Bus.UnsubscribeCount);
        Assert.False(relay.IsSubscribed);
        Assert.True(relay.ExecuteTask.IsCompleted);
    }

    private static string CreateMessage(
        Guid origin,
        string[] types,
        Guid[] zoneIds,
        int version = 1
    ) =>
        JsonSerializer.Serialize(
            new
            {
                v = version,
                origin,
                types,
                zoneIds,
            }
        );

    private static async Task WaitForAsync(Func<bool> condition, CancellationToken stoppingToken)
    {
        while (!condition())
            await Task.Delay(TimeSpan.FromMilliseconds(10), stoppingToken);
    }

    /// <summary>Captures the relay's cache calls without accessing a data store.</summary>
    private sealed class TestRelay(FakeConnection connection, Guid? origin = null)
        : ValkeyChangeRelay(connection, origin ?? Origin, [typeof(TestRelay)], NullLogger.Instance),
            IAsyncDisposable
    {
        /// <summary>The received changes before any cache work.</summary>
        public Channel<(Type[] Types, Guid[] ZoneIds)> Applied { get; } =
            Channel.CreateUnbounded<(Type[], Guid[])>();

        /// <summary>The subscription status at the time of each cache refresh.</summary>
        public Channel<bool> Refreshed { get; } = Channel.CreateUnbounded<bool>();

        /// <summary>Represents the types reported by a local save.</summary>
        public void ChangeTypes(IReadOnlyCollection<Type> types) => PublishTypes(types);

        /// <summary>Represents a zone change reported by a local event.</summary>
        public void ChangeZone(Guid id) => PublishZone(id);

        /// <inheritdoc />
        protected override Task ApplyAsync(
            IReadOnlyCollection<Type> types,
            IReadOnlyCollection<Guid> zoneIds,
            CancellationToken stoppingToken
        ) =>
            Applied.Writer.WriteAsync((types.ToArray(), zoneIds.ToArray()), stoppingToken).AsTask();

        /// <inheritdoc />
        protected override Task RefreshAllAsync(CancellationToken stoppingToken) =>
            Refreshed.Writer.WriteAsync(IsSubscribed, stoppingToken).AsTask();

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            using CancellationTokenSource deadline = new(TestTimeout);
            await StopAsync(deadline.Token);
            Dispose();
        }
    }

    /// <summary>Exposes a fake Valkey subscriber with separately controlled command availability.</summary>
    private sealed class FakeConnection : IValkeyConnection
    {
        private volatile bool isConnected = true;

        /// <summary>
        ///     The relay and the test driver share one proxy so the test can deliver messages to the
        ///     subscriptions the relay creates.
        /// </summary>
        public FakeConnection()
        {
            Subscriber = DispatchProxy.Create<ISubscriber, FakeSubscriber>();
            Bus = (FakeSubscriber)Subscriber;
        }

        /// <inheritdoc />
        public bool IsConnected
        {
            get
            {
                ConnectionChecked.TrySetResult();
                return isConnected;
            }
            set => isConnected = value;
        }

        /// <summary>Signals the first observation of command connectivity.</summary>
        public TaskCompletionSource ConnectionChecked { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public ISubscriber Subscriber { get; }

        /// <inheritdoc />
        public IDatabase Database => throw new NotSupportedException();

        /// <summary>The subscriber used to inspect or simulate message delivery.</summary>
        public FakeSubscriber Bus { get; }

        /// <inheritdoc />
        public event EventHandler Reconnected;

        /// <inheritdoc />
        public string Key(string suffix) => $"test:{suffix}";

        /// <summary>Makes the command connection available and signals recovery.</summary>
        public void Restore()
        {
            IsConnected = true;
            SignalRestored();
        }

        /// <summary>Simulates the client's physical connection restore callback.</summary>
        public void SignalRestored() => Reconnected?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    ///     Implements the required subscriber calls for the fake connection. The runtime proxy
    ///     derives from this type and dispatches calls made through <see cref="ISubscriber" />.
    /// </summary>
    public class FakeSubscriber : DispatchProxy
    {
        private static readonly IPEndPoint Server = new(IPAddress.Loopback, 0);
        private int subscribeCount;
        private int unsubscribeCount;
        private Action<RedisChannel, RedisValue> handler;
        private RedisChannel channel;

        /// <summary>Controls whether the subscription is active independently of command access.</summary>
        public volatile bool SubscriptionOnline = true;

        /// <summary>The server response to the subscribe request.</summary>
        public Task SubscribeResult { get; set; } = Task.CompletedTask;

        /// <summary>The number of registered subscribe calls.</summary>
        public int SubscribeCount => Volatile.Read(ref subscribeCount);

        /// <summary>The number of registered unsubscribe calls.</summary>
        public int UnsubscribeCount => Volatile.Read(ref unsubscribeCount);

        /// <summary>Captures publishes issued by the worker.</summary>
        public Channel<(RedisChannel Channel, RedisValue Payload)> Published { get; } =
            Channel.CreateUnbounded<(RedisChannel, RedisValue)>();

        /// <summary>Delivers a message through the registered callback.</summary>
        public void Deliver(RedisValue value) => Volatile.Read(ref handler).Invoke(channel, value);

        /// <inheritdoc />
        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            switch (targetMethod.Name)
            {
                case nameof(ISubscriber.SubscribeAsync):
                    channel = (RedisChannel)args[0];
                    Volatile.Write(ref handler, (Action<RedisChannel, RedisValue>)args[1]);
                    Interlocked.Increment(ref subscribeCount);
                    return SubscribeResult;
                case nameof(ISubscriber.UnsubscribeAsync):
                    Volatile.Write(ref handler, null);
                    Interlocked.Increment(ref unsubscribeCount);
                    return Task.CompletedTask;
                case nameof(ISubscriber.IsConnected):
                    return SubscriptionOnline;
                case nameof(ISubscriber.SubscribedEndpoint):
                    return SubscriptionOnline && Volatile.Read(ref handler) is not null
                        ? Server
                        : null;
                case nameof(ISubscriber.PublishAsync):
                    Published.Writer.TryWrite(((RedisChannel)args[0], (RedisValue)args[1]));
                    return Task.FromResult(1L);
                default:
                    throw new NotSupportedException(targetMethod.Name);
            }
        }
    }
}
