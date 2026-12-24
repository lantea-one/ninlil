using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Ninlil.Common.Valkey;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.EngineHosts;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Events.Broker;
using Ninlil.Web.Hubs;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises the live feed across two hosts connected to the same Valkey server. The
///     SignalR clients use authenticated long polling through TestServer, and a fake broker can
///     pass the writer's envelope through the reader's production broker consumer.
/// </summary>
[Collection(WebTestCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class ValkeyBackplaneTests(NinlilDnsWebApplicationFactory factory)
{
    private static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LateDeliveryWindow = TimeSpan.FromMilliseconds(750);

    /// <summary>
    ///     A zone event crosses the backplane once, even when the configured broker also
    ///     delivers the envelope to the reader.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ZoneEvent_FromTheOtherHost_ReachesTheReaderExactlyOnce(bool withBroker)
    {
        DnsZoneChangedEvent published = NewZoneEvent();
        TestBroker broker = withBroker ? new(published.ZoneId) : null;
        await using TestDeployment deployment = new();
        await deployment.Valkey.StartAsync();
        using WebApplicationFactory<Program> writer = deployment.StartHost(factory, broker?.Writer);
        using WebApplicationFactory<Program> reader = deployment.StartHost(
            factory,
            broker?.Reader,
            broker
        );
        string token = await CreateUserTokenAsync(reader, DnsEventsHub.ZoneEventsPermission);
        await using HubConnection client = NewConnection(reader, token);
        using ZoneInbox inbox = new(client, published.ZoneId);

        await client.StartAsync().WaitAsync(DeliveryTimeout);
        await WaitForLocalZoneFeedAsync(reader, client);

        try
        {
            Publish(writer, published);
            Assert.Equal(published, await inbox.ReadAsync(DeliveryTimeout));
        }
        finally
        {
            // Hold the broker copy until SignalR receives the backplane copy. This ensures
            // broker-only delivery cannot satisfy the cross-host assertion.
            broker?.Release();
        }

        if (broker is not null)
            await broker.DeliveredRemotely.WaitAsync(DeliveryTimeout);

        await inbox.AssertNoMoreDeliveriesAsync();
    }

    /// <summary>Peers apply the connected reader's grants to relayed zone messages.</summary>
    [Fact]
    public async Task ZoneEvent_FromTheOtherHost_UsesCurrentZoneGrants()
    {
        await using TestDeployment deployment = new();
        await deployment.Valkey.StartAsync();
        using WebApplicationFactory<Program> writer = deployment.StartHost(factory);
        using WebApplicationFactory<Program> reader = deployment.StartHost(factory);
        using HttpClient admin = writer.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            await SignInAsync(
                admin,
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );
        string name = $"hub-scoped-{Guid.NewGuid():N}.test";
        using HttpResponseMessage create = await admin.PostAsJsonAsync(
            "/api/zones",
            new { name, type = "Primary" }
        );
        create.EnsureSuccessStatusCode();
        ZoneDetail allowedZone = await create.Content.ReadFromJsonAsync<ZoneDetail>();
        DnsZoneChangedEvent allowed = new(DateTimeOffset.UtcNow, allowedZone.Id, name);
        DnsZoneChangedEvent denied = NewZoneEvent();

        string token = await CreateUserTokenAsync(
            reader,
            DnsEventsHub.ZoneEventsPermission,
            allowedZone.Id
        );
        await using HubConnection client = NewConnection(reader, token);
        using ZoneInbox deniedInbox = new(client, denied.ZoneId);
        await client.StartAsync().WaitAsync(DeliveryTimeout);
        await WaitForLocalZoneFeedAsync(reader, client, allowedZone.Id);

        // Verify the peer handles the denied event before delivering the allowed event from
        // the same queue. A unique marker name distinguishes it from local readiness probes.
        using ZoneInbox allowedInbox = new(client, allowed.ZoneId, allowed.ZoneName);
        Publish(writer, denied);
        Publish(writer, allowed);
        Assert.Equal(allowed, await allowedInbox.ReadAsync(DeliveryTimeout));
        await deniedInbox.AssertNoMoreDeliveriesAsync();
    }

    /// <summary>
    ///     The peer forwards a zone event only to clients whose token grants zones:read.
    ///     A permitted marker verifies the other connection receives cross-host traffic.
    /// </summary>
    [Fact]
    public async Task ZoneEvent_FromTheOtherHost_RespectsTheReadersConnectionPermissions()
    {
        await using TestDeployment deployment = new();
        await deployment.Valkey.StartAsync();
        using WebApplicationFactory<Program> writer = deployment.StartHost(factory);
        using WebApplicationFactory<Program> reader = deployment.StartHost(factory);

        string allowed = await CreateUserTokenAsync(reader, DnsEventsHub.ZoneEventsPermission);
        string limited = await CreateUserTokenAsync(reader, DnsEventsHub.CacheEventsPermission);
        await using HubConnection zoneClient = NewConnection(reader, allowed);
        await using HubConnection cacheClient = NewConnection(reader, limited);

        DnsZoneChangedEvent zone = NewZoneEvent();
        using ZoneInbox allowedInbox = new(zoneClient, zone.ZoneId);
        using ZoneInbox limitedInbox = new(cacheClient, zone.ZoneId);
        await zoneClient.StartAsync().WaitAsync(DeliveryTimeout);
        await cacheClient.StartAsync().WaitAsync(DeliveryTimeout);

        await WaitForLocalZoneFeedAsync(reader, zoneClient);
        DnsCacheEvictedEvent marker = new(DateTimeOffset.UtcNow, $"test-{Guid.NewGuid():N}", 1);

        TaskCompletionSource allowedMarker = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        using IDisposable markerSubscription = cacheClient.On<DnsCacheEvictedEvent>(
            "DnsCacheEvicted",
            message =>
            {
                if (message.Reason == marker.Reason)
                    allowedMarker.TrySetResult();
            }
        );

        // A replayed test marker also removes the hub handshake race for this permission group.
        await WaitForMarkerAsync(reader, allowedMarker.Task, marker);

        DnsCacheEvictedEvent remoteMarker = marker with { Reason = $"{marker.Reason}-remote" };
        TaskCompletionSource remoteReceived = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        using IDisposable remoteSubscription = cacheClient.On<DnsCacheEvictedEvent>(
            "DnsCacheEvicted",
            message =>
            {
                if (message.Reason == remoteMarker.Reason)
                    remoteReceived.TrySetResult();
            }
        );

        Publish(writer, zone);
        Publish(writer, remoteMarker);
        Assert.Equal(zone, await allowedInbox.ReadAsync(DeliveryTimeout));
        await remoteReceived.Task.WaitAsync(DeliveryTimeout);
        await limitedInbox.AssertNoMoreDeliveriesAsync();
    }

    /// <summary>
    ///     A viewer can join during a Valkey outage, receive local events immediately, and
    ///     receive events from the other host when Valkey returns.
    /// </summary>
    [Fact]
    public async Task ZoneFeed_ViewerJoinsDuringOutage_RecoversWithoutAClientReconnect()
    {
        await using TestDeployment deployment = new();
        await deployment.Valkey.StartAsync();
        await using ValkeyTcpRelay relay = new(deployment.Valkey.EndPoint);
        using WebApplicationFactory<Program> first = deployment.StartHost(
            factory,
            endpoint: relay.EndPoint
        );
        using WebApplicationFactory<Program> second = deployment.StartHost(
            factory,
            endpoint: relay.EndPoint
        );

        string firstToken = await CreateUserTokenAsync(first, DnsEventsHub.ZoneEventsPermission);
        string secondToken = await CreateUserTokenAsync(second, DnsEventsHub.ZoneEventsPermission);
        await using HubConnection firstClient = NewConnection(first, firstToken);
        await using HubConnection secondClient = NewConnection(second, secondToken);
        await firstClient.StartAsync().WaitAsync(DeliveryTimeout);
        await secondClient.StartAsync().WaitAsync(DeliveryTimeout);
        await WaitForLocalZoneFeedAsync(first, firstClient);
        await WaitForLocalZoneFeedAsync(second, secondClient);

        IValkeyConnection firstValkey = first.Services.GetRequiredService<IValkeyConnection>();
        IValkeyConnection secondValkey = second.Services.GetRequiredService<IValkeyConnection>();
        await WaitForConnectionStateAsync(firstValkey, secondValkey, connected: true);
        await deployment.Valkey.StopAsync();
        await WaitForConnectionStateAsync(firstValkey, secondValkey, connected: false);

        await using HubConnection outageClient = NewConnection(second, secondToken);
        await outageClient.StartAsync().WaitAsync(DeliveryTimeout);
        await WaitForLocalZoneFeedAsync(second, outageClient);
        string outageConnectionId = outageClient.ConnectionId;
        Assert.NotNull(outageConnectionId);

        DnsZoneChangedEvent firstEvent = NewZoneEvent();
        DnsZoneChangedEvent secondEvent = NewZoneEvent();
        using ZoneInbox firstInbox = new(firstClient, firstEvent.ZoneId);
        using ZoneInbox secondInbox = new(secondClient, secondEvent.ZoneId);
        using ZoneInbox outageInbox = new(outageClient, secondEvent.ZoneId);
        Publish(first, firstEvent);
        Publish(second, secondEvent);

        Assert.Equal(firstEvent, await firstInbox.ReadAsync(DeliveryTimeout));
        Assert.Equal(secondEvent, await secondInbox.ReadAsync(DeliveryTimeout));
        Assert.Equal(secondEvent, await outageInbox.ReadAsync(DeliveryTimeout));

        await deployment.Valkey.StartAsync();
        relay.ForwardTo(deployment.Valkey.EndPoint);
        await WaitForConnectionStateAsync(firstValkey, secondValkey, connected: true);

        // The command connection can return before the SignalR subscription. Wait for a
        // peer marker, then publish a fresh event once to verify delivery on the same connection.
        DnsZoneChangedEvent marker = NewZoneEvent();
        using ZoneInbox ready = new(outageClient, marker.ZoneId);
        await WaitForMarkerAsync(first, ready.ReadAsync(DeliveryTimeout), marker);

        DnsZoneChangedEvent restored = NewZoneEvent();
        using ZoneInbox restoredInbox = new(outageClient, restored.ZoneId);
        Publish(first, restored);

        Assert.Equal(restored, await restoredInbox.ReadAsync(DeliveryTimeout));
        Assert.Equal(outageConnectionId, outageClient.ConnectionId);
        await restoredInbox.AssertNoMoreDeliveriesAsync();
    }

    /// <summary>
    ///     A shared Valkey server carries the feed only to hosts using the sender's prefix.
    /// </summary>
    [Fact]
    public async Task ZoneEvent_OnSharedValkey_StaysWithinTheConfiguredPrefix()
    {
        await using TestDeployment deployment = new();
        await deployment.Valkey.StartAsync();
        using WebApplicationFactory<Program> writer = deployment.StartHost(factory);
        using WebApplicationFactory<Program> matching = deployment.StartHost(factory);
        using WebApplicationFactory<Program> separate = deployment.StartHost(
            factory,
            separatePrefix: true
        );

        string matchingToken = await CreateUserTokenAsync(
            matching,
            DnsEventsHub.ZoneEventsPermission
        );
        string separateToken = await CreateUserTokenAsync(
            separate,
            DnsEventsHub.ZoneEventsPermission
        );
        await using HubConnection matchingClient = NewConnection(matching, matchingToken);
        await using HubConnection separateClient = NewConnection(separate, separateToken);
        await matchingClient.StartAsync().WaitAsync(DeliveryTimeout);
        await separateClient.StartAsync().WaitAsync(DeliveryTimeout);
        await WaitForLocalZoneFeedAsync(matching, matchingClient);
        await WaitForLocalZoneFeedAsync(separate, separateClient);

        DnsZoneChangedEvent published = NewZoneEvent();
        using ZoneInbox matchingInbox = new(matchingClient, published.ZoneId);
        using ZoneInbox separateInbox = new(separateClient, published.ZoneId);
        Publish(writer, published);

        Assert.Equal(published, await matchingInbox.ReadAsync(DeliveryTimeout));
        await separateInbox.AssertNoMoreDeliveriesAsync();
    }

    /// <summary>
    ///     A blocked SignalR send on the peer must use the same bounded group queue as local
    ///     activity. Queue overflow is visible before the viewer starts reading again.
    /// </summary>
    [Fact]
    public async Task PeerQueries_WhenAViewerStalls_OverflowTheBoundedFeedQueue()
    {
        await using TestDeployment deployment = new();
        await deployment.Valkey.StartAsync();
        using WebApplicationFactory<Program> writer = deployment.StartHost(factory);
        DnsEventsHubBroadcasterTests.FakeHubContext hub = new();
        var viewer = hub.Fake.Viewer(DnsEventsHub.GroupName(DnsEventsHub.QueryEventsPermission));
        viewer.Block();
        using WebApplicationFactory<Program> reader = deployment.StartHost(factory, hub: hub);
        var feed = reader.Services.GetRequiredService<DnsEventsHubBroadcaster>();
        DnsQueryAnsweredEvent query = new(
            DateTimeOffset.UtcNow,
            DnsTransportProtocolEnum.Udp,
            IPAddress.Parse("192.0.2.10"),
            "busy.test",
            DnsResourceRecordTypeEnum.A,
            DnsResponseCodeEnum.NoError,
            1
        );
        try
        {
            await WaitForMarkerAsync(writer, viewer.FirstSendEntered, query);
            // The counter includes every permission group since startup. An earlier drop
            // cannot show that the queue behind this stalled send has filled.
            long dropsAtStall = feed.DroppedCount;
            using CancellationTokenSource deadline = new(DeliveryTimeout);
            while (feed.DroppedCount == dropsAtStall)
            {
                Publish(writer, query);
                await Task.Delay(10, deadline.Token);
            }
            viewer.Release();
            await viewer.WaitForDeliveredAsync(3).WaitAsync(DeliveryTimeout);
            Assert.All(viewer.DeliveredNames(), name => Assert.Equal(query.QueriedName, name));
        }
        finally
        {
            viewer.Release();
        }
    }

    private static async Task<string> CreateUserTokenAsync(
        WebApplicationFactory<Program> host,
        string permission,
        Guid? allowedZoneId = null
    )
    {
        using HttpClient client = host.CreateClient();
        string adminToken = await SignInAsync(
            client,
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            adminToken
        );

        string userName = $"hub-backplane-{Guid.NewGuid():N}";
        const string password = "Hub-Backplane-Password-1234!";
        using HttpResponseMessage create = await client.PostAsJsonAsync(
            "/api/users",
            new
            {
                userName,
                password,
                email = $"{userName}@localhost.local",
                displayName = "Hub Test",
                allowedZoneIds = allowedZoneId is Guid zoneId ? new[] { zoneId } : null,
            }
        );
        create.EnsureSuccessStatusCode();
        UserSummary user = await create.Content.ReadFromJsonAsync<UserSummary>();

        using HttpResponseMessage grant = await client.PostAsJsonAsync(
            $"/api/users/{user.Id}/permissions",
            new UserPermissionRequest(permission)
        );
        Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);

        client.DefaultRequestHeaders.Authorization = null;
        return await SignInAsync(client, userName, password);
    }

    private static async Task<string> SignInAsync(HttpClient client, string user, string password)
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(user, password)
        );
        response.EnsureSuccessStatusCode();

        return (await response.Content.ReadFromJsonAsync<LoginResponse>()).AccessToken;
    }

    private static HubConnection NewConnection(WebApplicationFactory<Program> host, string token) =>
        new HubConnectionBuilder()
            .WithUrl(
                new Uri(host.Server.BaseAddress, "/hubs/events"),
                HttpTransportType.LongPolling,
                options =>
                {
                    options.HttpMessageHandlerFactory = _ => host.Server.CreateHandler();
                    options.AccessTokenProvider = () => Task.FromResult(token);
                }
            )
            .Build();

    private static async Task WaitForLocalZoneFeedAsync(
        WebApplicationFactory<Program> host,
        HubConnection client,
        Guid? allowedZoneId = null
    )
    {
        DnsZoneChangedEvent marker = NewZoneEvent();
        if (allowedZoneId.HasValue)
            marker = marker with { ZoneId = allowedZoneId.Value };
        using ZoneInbox inbox = new(client, marker.ZoneId, marker.ZoneName);
        await WaitForMarkerAsync(host, inbox.ReadAsync(DeliveryTimeout), marker);
    }

    private static async Task WaitForMarkerAsync(
        WebApplicationFactory<Program> host,
        Task received,
        IDnsServerEvent marker
    )
    {
        // The handshake can complete before the hub registers the connection for the feed.
        using CancellationTokenSource deadline = new(DeliveryTimeout);
        while (!received.IsCompleted && !deadline.IsCancellationRequested)
        {
            Publish(host, marker);
            await Task.WhenAny(received, Task.Delay(75, deadline.Token));
        }

        try
        {
            await received.WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            Assert.Fail("The client did not receive the feed marker.");
        }
    }

    private static async Task WaitForConnectionStateAsync(
        IValkeyConnection first,
        IValkeyConnection second,
        bool connected
    )
    {
        using CancellationTokenSource deadline = new(DeliveryTimeout);
        try
        {
            while (first.IsConnected != connected || second.IsConnected != connected)
                await Task.Delay(25, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            Assert.Fail($"Both hosts must report Valkey connected={connected}.");
        }
    }

    private static DnsZoneChangedEvent NewZoneEvent() =>
        new(DateTimeOffset.UtcNow, Guid.NewGuid(), $"hub-{Guid.NewGuid():N}.test");

    private static void Publish(WebApplicationFactory<Program> host, IDnsServerEvent domainEvent) =>
        host.Services.GetRequiredService<IDnsServerEventPublisher>().Publish(domainEvent);

    /// <summary>Collects one zone's events so a test can check delivery and catch duplicates.</summary>
    private sealed class ZoneInbox : IDisposable
    {
        private readonly Channel<DnsZoneChangedEvent> events =
            Channel.CreateUnbounded<DnsZoneChangedEvent>();
        private readonly IDisposable subscription;

        /// <summary>Collects events for the zone and optional marker name on one connection.</summary>
        public ZoneInbox(HubConnection connection, Guid zoneId, string zoneName = null)
        {
            subscription = connection.On<DnsZoneChangedEvent>(
                "DnsZoneChanged",
                message =>
                {
                    if (
                        message.ZoneId == zoneId
                        && (zoneName is null || message.ZoneName == zoneName)
                    )
                        events.Writer.TryWrite(message);
                }
            );
        }

        /// <summary>Waits up to the specified timeout for the next event.</summary>
        public async Task<DnsZoneChangedEvent> ReadAsync(TimeSpan timeout)
        {
            using CancellationTokenSource deadline = new(timeout);
            try
            {
                return await events.Reader.ReadAsync(deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                Assert.Fail("The client did not receive the expected zone event.");
                return null;
            }
        }

        /// <summary>Checks that no further delivery arrives during the grace period.</summary>
        public async Task AssertNoMoreDeliveriesAsync()
        {
            using CancellationTokenSource deadline = new(LateDeliveryWindow);
            try
            {
                DnsZoneChangedEvent extra = await events.Reader.ReadAsync(deadline.Token);
                Assert.Fail($"The client received an unexpected zone event for {extra.ZoneId}.");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                // The absence of an event within the grace period is the expected result.
            }
        }

        /// <inheritdoc />
        public void Dispose() => subscription.Dispose();
    }

    /// <summary>
    ///     Simulates two subscribers to one event broker while the test controls when the target
    ///     zone event is delivered. The writer and reader still use their normal broker services.
    /// </summary>
    private sealed class TestBroker
        : IDnsServerRemoteEventSubscriber,
            IDnsServerEventSubscriber<DnsZoneChangedEvent>
    {
        private readonly TaskCompletionSource release = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly TaskCompletionSource remotelyDelivered = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        private readonly Guid expectedZoneId;
        private readonly Endpoint writer;
        private readonly Endpoint reader;

        /// <summary>Creates two broker endpoints for a test's zone event.</summary>
        public TestBroker(Guid expectedZoneId)
        {
            this.expectedZoneId = expectedZoneId;
            writer = new Endpoint(DeliverAsync);
            reader = new Endpoint(DeliverAsync);
        }

        /// <summary>Gets the fake transport for the event origin.</summary>
        public IDnsServerEventBrokerTransport Writer => writer;

        /// <summary>Gets the fake transport for the peer.</summary>
        public IDnsServerEventBrokerTransport Reader => reader;

        /// <summary>Completes when the peer's dispatcher handles the broker copy of the event.</summary>
        public Task DeliveredRemotely => remotelyDelivered.Task;

        /// <summary>Allows the broker to finish delivering the zone event.</summary>
        public void Release() => release.TrySetResult();

        /// <inheritdoc />
        public ValueTask HandleAsync(
            DnsZoneChangedEvent domainEvent,
            CancellationToken stoppingToken
        )
        {
            if (domainEvent.ZoneId == expectedZoneId)
                remotelyDelivered.TrySetResult();

            return ValueTask.CompletedTask;
        }

        private async Task DeliverAsync(
            DnsServerEventEnvelope envelope,
            CancellationToken stoppingToken
        )
        {
            if (
                envelope.EventTypeName == "DnsZoneChanged"
                && DnsServerEventEnvelopeCodec.TryDecode(envelope, out IDnsServerEvent domainEvent)
                && domainEvent is DnsZoneChangedEvent zone
                && zone.ZoneId == expectedZoneId
            )
            {
                await release.Task.WaitAsync(stoppingToken);
            }

            // As with a real broker, the origin also receives an echo. Its consumer drops it.
            await writer.ReceiveAsync(envelope, stoppingToken);
            await reader.ReceiveAsync(envelope, stoppingToken);
        }

        /// <summary>Moves a broker envelope to the consumer registered by the host.</summary>
        private sealed class Endpoint(Func<DnsServerEventEnvelope, CancellationToken, Task> deliver)
            : IDnsServerEventBrokerTransport
        {
            private readonly TaskCompletionSource<
                Func<DnsServerEventEnvelope, CancellationToken, Task>
            > receiver = new(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <inheritdoc />
            public bool IsConnected => receiver.Task.IsCompletedSuccessfully;

            /// <inheritdoc />
            public Task PublishAsync(
                DnsServerEventEnvelope envelope,
                CancellationToken stoppingToken
            ) => deliver(envelope, stoppingToken);

            /// <inheritdoc />
            public Task StartConsumingAsync(
                Func<DnsServerEventEnvelope, CancellationToken, Task> onEnvelopeReceived,
                CancellationToken stoppingToken
            )
            {
                receiver.SetResult(onEnvelopeReceived);
                return Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            }

            /// <summary>Invokes the host's real broker callback.</summary>
            public async Task ReceiveAsync(
                DnsServerEventEnvelope envelope,
                CancellationToken stoppingToken
            )
            {
                Func<DnsServerEventEnvelope, CancellationToken, Task> callback =
                    await receiver.Task.WaitAsync(stoppingToken);
                await callback(envelope, stoppingToken);
            }

            /// <inheritdoc />
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>Owns a Valkey container and an isolated database for the pair of web hosts.</summary>
    private sealed class TestDeployment : IAsyncDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory(
            "ninlil-valkey-backplane-"
        );
        private readonly string prefix = $"backplane-tests-{Guid.NewGuid():N}";

        /// <summary>Gets the Valkey server both hosts use for the backplane.</summary>
        public ValkeyHost Valkey { get; } = new();

        /// <summary>Starts one test host and optionally supplies a fake broker endpoint.</summary>
        public WebApplicationFactory<Program> StartHost(
            NinlilDnsWebApplicationFactory factory,
            IDnsServerEventBrokerTransport transport = null,
            TestBroker receiver = null,
            DnsEndPoint endpoint = null,
            bool separatePrefix = false,
            DnsEventsHubBroadcasterTests.FakeHubContext hub = null
        )
        {
            Dictionary<string, string> variables = new()
            {
                ["NINLIL_STORAGE_CONNECTION_STRING"] =
                    $"Data Source={Path.Combine(directory.FullName, "ninlil.sqlite3")};Pooling=False",
                ["NINLIL_DNS_SERVER_RUNTIME_SETTINGS_CONFIGURATION_FILE_PATH"] = Path.Combine(
                    directory.FullName,
                    "settings.json"
                ),
                ["NINLIL_VALKEY_CONNECTION_STRING"] = endpoint is null
                    ? Valkey.ConnectionString
                    : Valkey.BuildConnectionString(endpoint),
                ["NINLIL_VALKEY_KEY_PREFIX"] = separatePrefix ? $"{prefix}-separate" : prefix,
                ["NINLIL_VALKEY_ENABLE_SIGNAL_R_BACKPLANE"] = "true",
                ["NINLIL_VALKEY_ENABLE_CACHE_INVALIDATION"] = "false",
                ["NINLIL_DNS_SERVER_EVENTS_TRANSPORT"] = transport is null
                    ? "InMemory"
                    : "RabbitMq",
            };
            Dictionary<string, string> previous = variables.Keys.ToDictionary(
                name => name,
                Environment.GetEnvironmentVariable
            );

            try
            {
                // Program selects its store and transports before test DI overrides run.
                // WebTestCollection serializes these temporary process-wide assignments.
                foreach ((string name, string value) in variables)
                    Environment.SetEnvironmentVariable(name, value);

                return factory.CreateSecondHost(builder =>
                    builder.ConfigureTestServices(services =>
                    {
                        if (hub is not null)
                            services.AddSingleton(provider => new DnsEventsHubBroadcaster(
                                hub,
                                provider.GetRequiredService<ILogger<DnsEventsHubBroadcaster>>(),
                                provider.GetRequiredService<ZoneEventRecipients>(),
                                2
                            ));

                        if (transport is not null)
                        {
                            services.RemoveAll<IDnsServerEventBrokerTransport>();
                            services.AddSingleton(transport);
                        }

                        if (receiver is not null)
                            services.AddSingleton<IDnsServerEventSubscriber<DnsZoneChangedEvent>>(
                                receiver
                            );
                    })
                );
            }
            finally
            {
                foreach ((string name, string value) in previous)
                    Environment.SetEnvironmentVariable(name, value);
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            try
            {
                await Valkey.DisposeAsync();
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }
}
