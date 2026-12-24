using System.Net;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Extension;
using Ninlil.Dns.Server.QueryLog;
using Ninlil.Web.Hubs;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers <see cref="DnsEventsHubBroadcaster" /> with no host: the real event
///     publisher, dispatcher, query-log subscriber and broadcaster run on a service provider, and
///     a fake <see cref="IHubContext{THub}" /> stands in for the SignalR clients so a test decides
///     when a send completes. It proves that a viewer whose send never completes neither slows
///     the dispatcher nor costs a query-log entry, and that a healthy viewer receives every event
///     in order. Synchronisation is by task completion, never by sleeping; the timeouts only
///     bound how long a failing test waits.
/// </summary>
[Collection(WebTestCollection.Name)]
public class DnsEventsHubBroadcasterTests
{
    /// <summary>
    ///     This field is how long a test waits for something that must happen. It only bounds a
    ///     failing run.
    /// </summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    /// <summary>
    ///     Checks that a blocked SignalR send leaves event dispatch responsive and query logging
    ///     intact.
    /// </summary>
    [Fact]
    public async Task AViewerWhoseSendNeverCompletesDoesNotSlowTheDispatcherOrCostQueryLogEntries()
    {
        const int eventCount = 500;
        await using Harness harness = await Harness.StartAsync(eventCount);
        harness.QueryViewer.Block();

        Task allDelivered = harness.Counter.ExpectAsync(eventCount);
        for (int index = 0; index < eventCount; index++)
            harness.Publisher.Publish(Harness.CreateAnsweredEvent($"stuck-{index}.test"));

        // The counter is registered after the broadcaster, so it sees an event only once the
        // dispatcher has finished the broadcaster for it. A dispatcher held by the stuck viewer
        // never reaches the second event.
        Task winner = await Task.WhenAny(allDelivered, Task.Delay(Patience));

        Assert.Same(allDelivered, winner);
        Assert.Equal(0, harness.QueryLogQueue.DroppedCount);
    }

    /// <summary>
    ///     Checks that a responsive viewer receives the full query event stream in publish order.
    /// </summary>
    [Fact]
    public async Task AHealthyViewerReceivesEveryQueryEventInOrder()
    {
        const int eventCount = 200;
        await using Harness harness = await Harness.StartAsync(eventCount);

        for (int index = 0; index < eventCount; index++)
            harness.Publisher.Publish(Harness.CreateAnsweredEvent($"healthy-{index}.test"));

        await harness.QueryViewer.WaitForDeliveredAsync(eventCount).WaitAsync(Patience);

        List<string> expected = Enumerable
            .Range(0, eventCount)
            .Select(index => $"healthy-{index}.test")
            .ToList();
        Assert.Equal(expected, harness.QueryViewer.DeliveredNames());
        Assert.All(
            harness.QueryViewer.DeliveredMethods(),
            method => Assert.Equal("DnsQueryAnswered", method)
        );
    }

    /// <summary>
    ///     Checks that the broadcaster drops the oldest queued events and counts drops while a send is
    ///     blocked.
    /// </summary>
    [Fact]
    public async Task EventsBeyondTheBoundAreDroppedOldestFirstAndCountedWhileAViewerIsStuck()
    {
        const int capacity = 10;
        const int published = 25;
        FakeHubContext hubContext = new();
        FakeViewer viewer = hubContext.Fake.Viewer(
            DnsEventsHub.GroupName(DnsEventsHub.QueryEventsPermission)
        );
        viewer.Block();
        CapturingLogger<DnsEventsHubBroadcaster> logger = new();
        DnsEventsHubBroadcaster broadcaster = new(
            hubContext,
            logger,
            new ZoneEventRecipients(null),
            capacity
        );
        await broadcaster.StartAsync(CancellationToken.None);

        try
        {
            // The first event is taken by the sender loop and stays in flight; wait for it so
            // the rest of the count is exact.
            await broadcaster
                .HandleAsync(Harness.CreateAnsweredEvent("event-0.test"), CancellationToken.None)
                .AsTask()
                .WaitAsync(Patience);
            await viewer.FirstSendEntered.WaitAsync(Patience);

            for (int index = 1; index < published; index++)
                await broadcaster
                    .HandleAsync(
                        Harness.CreateAnsweredEvent($"event-{index}.test"),
                        CancellationToken.None
                    )
                    .AsTask()
                    .WaitAsync(Patience);

            // 24 queued behind the in-flight event, room for 10: the 14 oldest are gone.
            Assert.Equal(published - 1 - capacity, broadcaster.DroppedCount);
            Assert.Single(logger.Warnings);

            viewer.Release();
            await viewer.WaitForDeliveredAsync(1 + capacity).WaitAsync(Patience);
        }
        finally
        {
            viewer.Release();
            await broadcaster.StopAsync(CancellationToken.None).WaitAsync(Patience);
        }

        List<string> expected =
        [
            "event-0.test",
            .. Enumerable.Range(published - capacity, capacity).Select(i => $"event-{i}.test"),
        ];
        Assert.Equal(expected, viewer.DeliveredNames());
    }

    /// <summary>
    ///     Checks that shutdown completes when a pending send observes transport closure.
    /// </summary>
    [Fact]
    public async Task StopAsync_WhenTheTransportClosesDuringASend_CompletesTheSenderLoop()
    {
        FakeHubContext hubContext = new();
        FakeViewer viewer = hubContext.Fake.Viewer(
            DnsEventsHub.GroupName(DnsEventsHub.QueryEventsPermission)
        );
        viewer.Block(transportClosesOnCancellation: true);
        using DnsEventsHubBroadcaster broadcaster = new(
            hubContext,
            NullLogger<DnsEventsHubBroadcaster>.Instance,
            new ZoneEventRecipients(null)
        );
        await broadcaster.StartAsync(CancellationToken.None);

        try
        {
            await broadcaster
                .HandleAsync(Harness.CreateAnsweredEvent("shutdown.test"), CancellationToken.None)
                .AsTask()
                .WaitAsync(Patience);
            await viewer.FirstSendEntered.WaitAsync(Patience);
            await broadcaster.StopAsync(CancellationToken.None).WaitAsync(Patience);

            Assert.True(broadcaster.ExecuteTask.IsCompletedSuccessfully);
        }
        finally
        {
            viewer.Release();
        }
    }

    /// <summary>Checks that an event is sent to its designated permission group only.</summary>
    [Fact]
    public async Task AnEventIsSentOnlyToTheGroupOfItsPermission()
    {
        FakeHubContext hubContext = new();
        DnsEventsHubBroadcaster broadcaster = new(
            hubContext,
            NullLogger<DnsEventsHubBroadcaster>.Instance,
            new ZoneEventRecipients(null)
        );
        await broadcaster.StartAsync(CancellationToken.None);

        try
        {
            await broadcaster.HandleAsync(
                Harness.CreateAnsweredEvent("answered.test"),
                CancellationToken.None
            );
            await hubContext
                .Fake.Viewer(DnsEventsHub.GroupName(DnsEventsHub.QueryEventsPermission))
                .WaitForDeliveredAsync(1)
                .WaitAsync(Patience);
        }
        finally
        {
            await broadcaster.StopAsync(CancellationToken.None).WaitAsync(Patience);
        }

        foreach (string permission in DnsEventsHub.BroadcastPermissions)
        {
            int expected = permission == DnsEventsHub.QueryEventsPermission ? 1 : 0;
            Assert.Equal(
                expected,
                hubContext.Fake.Viewer(DnsEventsHub.GroupName(permission)).DeliveredNames().Count
            );
        }
    }

    /// <summary>
    ///     This class is a logger that keeps every warning, so a test can count how many were
    ///     written.
    /// </summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly List<string> _warnings = [];

        /// <summary>Exposes the captured warning messages for assertions.</summary>
        public List<string> Warnings
        {
            get
            {
                lock (_warnings)
                    return [.. _warnings];
            }
        }

        /// <summary>
        ///     Provides no scope because the fixture observes only warning messages.
        /// </summary>
        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <summary>Accepts logging calls so warnings reach the capture method.</summary>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>Records formatted warnings for later assertions.</summary>
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        )
        {
            if (logLevel == LogLevel.Warning)
                lock (_warnings)
                    _warnings.Add(formatter(state, exception));
        }
    }

    /// <summary>
    ///     This class owns a service provider with the real event bus, the query-log subscriber
    ///     and queue, the broadcaster over a fake hub context, and a counting subscriber that
    ///     runs after the broadcaster. It starts the dispatcher and the broadcaster (when it is
    ///     a hosted service) and stops them on disposal.
    /// </summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly List<IHostedService> _started = [];
        private readonly FakeHubContext _hubContext;

        private Harness(ServiceProvider provider, FakeHubContext hubContext)
        {
            _provider = provider;
            _hubContext = hubContext;
        }

        /// <summary>Exposes the SignalR viewer in the query events permission group.</summary>
        public FakeViewer QueryViewer =>
            _hubContext.Fake.Viewer(DnsEventsHub.GroupName(DnsEventsHub.QueryEventsPermission));

        /// <summary>Resolves the event publisher wired to the test dispatcher.</summary>
        public DnsServerEventPublisher Publisher =>
            _provider.GetRequiredService<DnsServerEventPublisher>();

        /// <summary>Exposes the subscriber that observes completion of event dispatch.</summary>
        public CountingSubscriber Counter => _provider.GetRequiredService<CountingSubscriber>();

        /// <summary>
        ///     Exposes the query log queue so tests can check that events reach logging.
        /// </summary>
        public DnsQueryLogQueue QueryLogQueue => _provider.GetRequiredService<DnsQueryLogQueue>();

        /// <summary>
        ///     Starts the isolated event dispatcher and broadcaster with query logging enabled.
        /// </summary>
        public static async Task<Harness> StartAsync(int publisherCapacity)
        {
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string>
                    {
                        // Room for the whole burst, so the publisher never drops an event here.
                        ["DnsServer:Events:Capacity"] = (publisherCapacity * 2).ToString(),
                        ["DnsServer:QueryLogging:Enable"] = "true",
                    }
                )
                .Build();

            FakeHubContext hubContext = new();
            ServiceCollection services = new();
            services.AddLogging();
            services.AddSingleton(configuration);
            services.AddNinlilDnsServerCore(configuration);
            services.Configure<QueryLoggingOptions>(
                configuration.GetSection(QueryLoggingOptions.SectionName)
            );
            services.AddSingleton<IHubContext<DnsEventsHub>>(hubContext);

            // Registration order is delivery order: the broadcaster first, then the query log,
            // then the counter, which therefore sees an event only after both have handled it.
            services.AddSingleton<ZoneEventRecipients>();
            services.AddSingleton<DnsEventsHubBroadcaster>();
            services.AddSingleton<IDnsServerEventSubscriber<DnsQueryAnsweredEvent>>(provider =>
                provider.GetRequiredService<DnsEventsHubBroadcaster>()
            );
            services.AddSingleton<DnsQueryLogQueue>();
            services.AddSingleton<
                IDnsServerEventSubscriber<DnsQueryAnsweredEvent>,
                DnsQueryLogSubscriber
            >();
            services.AddSingleton<CountingSubscriber>();
            services.AddSingleton<IDnsServerEventSubscriber<DnsQueryAnsweredEvent>>(provider =>
                provider.GetRequiredService<CountingSubscriber>()
            );
            Harness harness = new(services.BuildServiceProvider(), hubContext);

            // Program.cs registers the broadcaster's sender loop as a hosted service; the test
            // starts that loop and the dispatcher itself, since the host's other hosted services
            // need a database.
            List<IHostedService> toStart =
            [
                .. harness
                    ._provider.GetServices<IHostedService>()
                    .Where(service => service.GetType() == typeof(DnsServerEventDispatcher)),
            ];

            if (
                (object)harness._provider.GetRequiredService<DnsEventsHubBroadcaster>()
                is IHostedService broadcasterLoop
            )
                toStart.Add(broadcasterLoop);

            foreach (IHostedService service in toStart)
            {
                await service.StartAsync(CancellationToken.None);
                harness._started.Add(service);
            }

            return harness;
        }

        /// <summary>
        ///     Creates a query-answered event for testing the delivery of a named question.
        /// </summary>
        public static DnsQueryAnsweredEvent CreateAnsweredEvent(string queriedName) =>
            new(
                DateTimeOffset.UtcNow,
                DnsTransportProtocolEnum.Udp,
                IPAddress.Parse("192.0.2.10"),
                queriedName,
                DnsResourceRecordTypeEnum.A,
                DnsResponseCodeEnum.NoError,
                1
            );

        /// <summary>
        ///     Releases blocked sends, stops the started services and disposes the service provider.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            // Release a stuck viewer first, so no send outlives the test.
            _hubContext.Fake.ReleaseAll();

            foreach (IHostedService service in _started)
                await service.StopAsync(CancellationToken.None).WaitAsync(Patience);

            await _provider.DisposeAsync();
        }
    }

    /// <summary>
    ///     This class counts delivered query events and completes a task when the expected number
    ///     has arrived. It is registered last, so it marks the end of one event's delivery.
    /// </summary>
    private sealed class CountingSubscriber : IDnsServerEventSubscriber<DnsQueryAnsweredEvent>
    {
        private TaskCompletionSource _completion = new();
        private int _expected;
        private int _count;

        /// <summary>
        ///     Sets the target event count and returns a task that completes when it is reached.
        /// </summary>
        public Task ExpectAsync(int expected)
        {
            _completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            Volatile.Write(ref _count, 0);
            Volatile.Write(ref _expected, expected);
            return _completion.Task;
        }

        /// <summary>
        ///     Counts handled events and completes the test's wait at the expected count.
        /// </summary>
        public ValueTask HandleAsync(
            DnsQueryAnsweredEvent domainEvent,
            CancellationToken stoppingToken
        )
        {
            if (Interlocked.Increment(ref _count) == Volatile.Read(ref _expected))
                _completion.TrySetResult();

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    ///     This class is a fake <see cref="IHubContext{THub}" /> that exposes one
    ///     <see cref="FakeHubClients" />. Only <c>Clients.Group</c> is supported, which is all
    ///     the broadcaster uses.
    /// </summary>
    internal sealed class FakeHubContext : IHubContext<DnsEventsHub>
    {
        /// <summary>
        ///     Exposes the fake client collection so the test can inspect groups directly.
        /// </summary>
        public FakeHubClients Fake { get; } = new();

        /// <summary>
        ///     Supplies the collection that the broadcaster uses for group delivery.
        /// </summary>
        public IHubClients Clients => Fake;

        /// <summary>
        ///     Rejects group membership management because the fixture models clients only.
        /// </summary>
        public IGroupManager Groups => throw new NotSupportedException();
    }

    /// <summary>
    ///     This class is the fake <see cref="IHubClients" /> of <see cref="FakeHubContext" />: a
    ///     <see cref="FakeViewer" /> per SignalR group name, created on first use, so a test can
    ///     see exactly which group an event was sent to.
    /// </summary>
    internal sealed class FakeHubClients : IHubClients
    {
        private readonly Dictionary<string, FakeViewer> _viewers = [];

        /// <summary>
        ///     Rejects global broadcast because the fixture expects permission groups.
        /// </summary>
        public IClientProxy All => throw new NotSupportedException();

        /// <summary>Gets or creates a recording viewer for the supplied group.</summary>
        public FakeViewer Viewer(string groupName)
        {
            lock (_viewers)
            {
                if (!_viewers.TryGetValue(groupName, out FakeViewer viewer))
                    _viewers[groupName] = viewer = new FakeViewer();

                return viewer;
            }
        }

        /// <summary>Unblocks the sends of every viewer created by the fixture.</summary>
        public void ReleaseAll()
        {
            lock (_viewers)
                foreach (FakeViewer viewer in _viewers.Values)
                    viewer.Release();
        }

        /// <summary>
        ///     Rejects broadcast with exclusions because the fixture supports delivery to a single
        ///     group.
        /// </summary>
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) =>
            throw new NotSupportedException();

        /// <summary>
        ///     Rejects connection-specific delivery because the fixture models group sends only.
        /// </summary>
        public IClientProxy Client(string connectionId) => throw new NotSupportedException();

        /// <summary>
        ///     Rejects sends to a list of connection IDs because the fixture models group sends only.
        /// </summary>
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) =>
            throw new NotSupportedException();

        /// <summary>Routes a permission group send to its recording viewer.</summary>
        public IClientProxy Group(string groupName) => Viewer(groupName);

        /// <summary>
        ///     Rejects group delivery with exclusions because the fixture models whole groups.
        /// </summary>
        public IClientProxy GroupExcept(
            string groupName,
            IReadOnlyList<string> excludedConnectionIds
        ) => throw new NotSupportedException();

        /// <summary>
        ///     Rejects delivery to multiple groups in one call because the fixture expects one
        ///     permission group.
        /// </summary>
        public IClientProxy Groups(IReadOnlyList<string> groupNames) =>
            throw new NotSupportedException();

        /// <summary>
        ///     Rejects user-specific delivery because the fixture models group sends only.
        /// </summary>
        public IClientProxy User(string userId) => throw new NotSupportedException();

        /// <summary>
        ///     Rejects delivery to multiple user IDs because the fixture models group sends only.
        /// </summary>
        public IClientProxy Users(IReadOnlyList<string> userIds) =>
            throw new NotSupportedException();
    }

    /// <summary>
    ///     This class is the fake client proxy of one SignalR group. By default a send completes
    ///     at once and is recorded; after <see cref="Block" /> a send does not complete until
    ///     <see cref="Release" /> or the send's token is cancelled, like a connection that
    ///     stopped reading.
    /// </summary>
    internal sealed class FakeViewer : IClientProxy
    {
        private readonly object _gate = new();
        private readonly List<(string Method, string Name)> _delivered = [];
        private TaskCompletionSource _release;
        private bool _transportClosesOnCancellation;
        private TaskCompletionSource _deliveredWaiter;
        private int _deliveredTarget;
        private readonly TaskCompletionSource _firstEntered = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        /// <summary>
        ///     Completes when the first send enters the fake viewer, even if delivery is blocked.
        /// </summary>
        public Task FirstSendEntered => _firstEntered.Task;

        /// <summary>
        ///     Prevents sends from completing until release or cancellation, with optional transport
        ///     failure on cancel.
        /// </summary>
        public void Block(bool transportClosesOnCancellation = false)
        {
            lock (_gate)
            {
                _transportClosesOnCancellation = transportClosesOnCancellation;
                _release = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
            }
        }

        /// <summary>Lets blocked sends complete and be recorded.</summary>
        public void Release()
        {
            lock (_gate)
                _release?.TrySetResult();
        }

        /// <summary>Completes after the indicated number of sends have been recorded.</summary>
        public Task WaitForDeliveredAsync(int count)
        {
            lock (_gate)
            {
                if (_delivered.Count >= count)
                    return Task.CompletedTask;

                _deliveredTarget = count;
                _deliveredWaiter = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                return _deliveredWaiter.Task;
            }
        }

        /// <summary>
        ///     Returns delivered query names in the order the fixture recorded them.
        /// </summary>
        public List<string> DeliveredNames()
        {
            lock (_gate)
                return _delivered.Select(item => item.Name).ToList();
        }

        /// <summary>Returns delivered SignalR method names in delivery order.</summary>
        public List<string> DeliveredMethods()
        {
            lock (_gate)
                return _delivered.Select(item => item.Method).ToList();
        }

        /// <summary>
        ///     Records the send or waits for release while simulating a blocked transport.
        /// </summary>
        public async Task SendCoreAsync(
            string method,
            object[] args,
            CancellationToken cancellationToken = default
        )
        {
            TaskCompletionSource release;
            lock (_gate)
                release = _release;

            _firstEntered.TrySetResult();

            if (release is not null)
                try
                {
                    await release.Task.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException exception) when (_transportClosesOnCancellation)
                {
                    throw new IOException("The transport closed during the send.", exception);
                }

            lock (_gate)
            {
                _delivered.Add((method, ((DnsQueryAnsweredEvent)args[0]).QueriedName));

                if (_deliveredWaiter is not null && _delivered.Count >= _deliveredTarget)
                    _deliveredWaiter.TrySetResult();
            }
        }
    }
}
