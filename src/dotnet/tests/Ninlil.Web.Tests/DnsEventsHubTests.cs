using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Web.Hubs;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers the SignalR hub at <c>/hubs/events</c> on the shared in-process host. A
///     <see cref="HubConnection" /> connects with long polling through <c>TestServer</c> and a
///     bearer token, an event is published through the host's
///     <see cref="IDnsServerEventPublisher" />, and the test waits for it to arrive. It covers the
///     bootstrap administrator receiving a zone event, an anonymous connection being refused, and
///     query events reaching only users granted <c>querylog:read</c> directly.
/// </summary>
[Collection(WebTestCollection.Name)]
public class DnsEventsHubTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>
    ///     A zone event published through the server event bus reaches the authenticated hub
    ///     client with the same zone identity.
    /// </summary>
    [Fact]
    public async Task AnAuthenticatedClientReceivesAnEventPublishedThroughServerCoresOwnEventBus()
    {
        await using HubConnection connection = CreateConnection(
            await SignInAsync(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );
        DnsZoneChangedEvent publishedEvent = new(
            DateTimeOffset.UtcNow,
            Guid.NewGuid(),
            "example.test"
        );
        TaskCompletionSource<DnsZoneChangedEvent> received = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        connection.On<DnsZoneChangedEvent>(
            "DnsZoneChanged",
            domainEvent =>
            {
                if (domainEvent.ZoneId == publishedEvent.ZoneId)
                    received.TrySetResult(domainEvent);
            }
        );

        await StartInGroupAsync(connection, DnsEventsHub.ZoneEventsPermission);
        Publish(publishedEvent);

        DnsZoneChangedEvent receivedEvent = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(publishedEvent.ZoneId, receivedEvent.ZoneId);
        Assert.Equal(publishedEvent.ZoneName, receivedEvent.ZoneName);
    }

    /// <summary>
    ///     Starting the hub connection anonymously fails with an unauthorized HTTP status.
    /// </summary>
    [Fact]
    public async Task ConnectingToTheHubWithoutAuthenticationFails()
    {
        await using HubConnection connection = new HubConnectionBuilder()
            .WithUrl(
                new Uri(factory.Server.BaseAddress, "/hubs/events"),
                Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling,
                options => options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler()
            )
            .Build();

        // The negotiate request is refused, and the client reports the refusal as an
        // HttpRequestException that carries the status code.
        HttpRequestException failure = await Assert.ThrowsAsync<HttpRequestException>(() =>
            connection.StartAsync()
        );
        Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
    }

    /// <summary>
    ///     A client without query-log permission does not receive the query notification used by
    ///     the test.
    /// </summary>
    [Fact]
    public async Task AUserWithoutQueryLogReadReceivesNoQueryEvents()
    {
        string accessToken = await CreateUserAndSignInAsync("zones:read");
        await using HubConnection connection = CreateConnection(accessToken);
        await using HubConnection permitted = CreateConnection(
            await SignInAsync(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );

        string queriedName = $"{Guid.NewGuid():N}.hidden.test";
        TaskCompletionSource control = new(TaskCreationOptions.RunContinuationsAsynchronously);
        permitted.On<JsonElement>(
            "DnsQueryReceived",
            payload =>
            {
                if (payload.GetProperty("queriedName").GetString() == queriedName)
                    control.TrySetResult();
            }
        );
        List<string> receivedQueryNames = [];
        connection.On<JsonElement>(
            "DnsQueryReceived",
            payload =>
            {
                lock (receivedQueryNames)
                    receivedQueryNames.Add(payload.GetProperty("queriedName").GetString());
            }
        );

        Guid zoneId = Guid.NewGuid();
        TaskCompletionSource zoneEventReceived = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        connection.On<DnsZoneChangedEvent>(
            "DnsZoneChanged",
            domainEvent =>
            {
                if (domainEvent.ZoneId == zoneId)
                    zoneEventReceived.TrySetResult();
            }
        );

        await StartInGroupAsync(connection, DnsEventsHub.ZoneEventsPermission);
        await StartInGroupAsync(permitted, DnsEventsHub.QueryEventsPermission);

        Publish(CreateQueryReceivedEvent(queriedName));
        Publish(new DnsZoneChangedEvent(DateTimeOffset.UtcNow, zoneId, "visible.test"));

        // The permission groups have independent sender loops. Confirm both deliveries
        // before allowing time for an unexpected query to reach the restricted connection.
        await Task.WhenAll(zoneEventReceived.Task, control.Task)
            .WaitAsync(TimeSpan.FromSeconds(10));

        await Task.Delay(TimeSpan.FromMilliseconds(500));

        lock (receivedQueryNames)
            Assert.DoesNotContain(queriedName, receivedQueryNames);
    }

    /// <summary>
    ///     Granting query-log read permission lets the hub deliver the fixture's query
    ///     notifications.
    /// </summary>
    [Fact]
    public async Task AUserWithQueryLogReadReceivesQueryEvents()
    {
        string accessToken = await CreateUserAndSignInAsync("querylog:read");
        await using HubConnection connection = CreateConnection(accessToken);

        string queriedName = $"{Guid.NewGuid():N}.visible.test";
        TaskCompletionSource queryEventReceived = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        connection.On<JsonElement>(
            "DnsQueryReceived",
            payload =>
            {
                if (payload.GetProperty("queriedName").GetString() == queriedName)
                    queryEventReceived.TrySetResult();
            }
        );

        await StartInGroupAsync(connection, DnsEventsHub.QueryEventsPermission);

        Publish(CreateQueryReceivedEvent(queriedName));

        await queryEventReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    /// <summary>
    ///     This method creates a user holding only the given permission, granted directly rather
    ///     than through a role, signs them in, and returns their access token.
    /// </summary>
    private async Task<string> CreateUserAndSignInAsync(string permission)
    {
        HttpClient adminClient = factory.CreateClient();
        adminClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            await SignInAsync(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );

        string userName = $"hub-test-user-{Guid.NewGuid():N}";
        const string password = "Hub-Test-Password-1234!";

        HttpResponseMessage createResponse = await adminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(userName, password, $"{userName}@localhost.local", "Hub Test")
        );
        createResponse.EnsureSuccessStatusCode();
        UserSummary user = await createResponse.Content.ReadFromJsonAsync<UserSummary>();

        HttpResponseMessage grantResponse = await adminClient.PostAsJsonAsync(
            $"/api/users/{user.Id}/permissions",
            new UserPermissionRequest(permission)
        );
        Assert.Equal(HttpStatusCode.NoContent, grantResponse.StatusCode);

        return await SignInAsync(userName, password);
    }

    private async Task<string> SignInAsync(string userName, string password)
    {
        HttpResponseMessage loginResponse = await factory
            .CreateClient()
            .PostAsJsonAsync("/api/auth/login", new LoginRequest(userName, password));
        loginResponse.EnsureSuccessStatusCode();
        LoginResponse login = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();

        return login.AccessToken;
    }

    /// <summary>
    ///     This method builds a long-polling hub connection that presents the given access token
    ///     because TestServer handles HTTP requests without a WebSocket upgrade.
    /// </summary>
    private HubConnection CreateConnection(string accessToken) =>
        new HubConnectionBuilder()
            .WithUrl(
                new Uri(factory.Server.BaseAddress, "/hubs/events"),
                Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling,
                options =>
                {
                    options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                    options.AccessTokenProvider = () => Task.FromResult(accessToken);
                }
            )
            .Build();

    // The SignalR handshake can finish before OnConnectedAsync has authorized the viewer
    // and joined its groups. Probe the expected group without replaying the event under test.
    private async Task StartInGroupAsync(HubConnection connection, string permission)
    {
        Guid marker = Guid.NewGuid();
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable subscription = connection.On<Guid>(
            "FeedReady",
            id =>
            {
                if (id == marker)
                    ready.TrySetResult();
            }
        );
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        await connection.StartAsync(deadline.Token);
        IClientProxy group = factory
            .Services.GetRequiredService<IHubContext<DnsEventsHub>>()
            .Clients.Group(DnsEventsHub.GroupName(permission));
        while (!ready.Task.IsCompleted)
        {
            deadline.Token.ThrowIfCancellationRequested();
            await group.SendAsync("FeedReady", marker, deadline.Token);
            await Task.WhenAny(ready.Task, Task.Delay(50, deadline.Token));
        }
    }

    private void Publish(IDnsServerEvent domainEvent)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IDnsServerEventPublisher>().Publish(domainEvent);
    }

    private static DnsQueryReceivedEvent CreateQueryReceivedEvent(string queriedName) =>
        new(
            DateTimeOffset.UtcNow,
            DnsTransportProtocolEnum.Udp,
            IPAddress.Parse("192.0.2.10"),
            queriedName,
            DnsResourceRecordTypeEnum.A
        );
}
