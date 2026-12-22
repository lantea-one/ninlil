using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Notifications.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests;

/// <summary>Exercises rendered delivery through an in-memory HTTP handler and delivery repository.</summary>
public sealed class WebhookChannelSenderTests
{
    /// <summary>A webhook template can supply the complete JSON document.</summary>
    [Fact]
    public async Task Deliver_WithATemplate_PostsTheRenderedBody()
    {
        using Harness harness = new();
        NotificationChannelEntity channel = CreateChannel("ntfy");
        channel.PayloadTemplate =
            """{"topic":"ninlil","message":"Zone {{event.zoneName}} changed"}""";

        await harness.Service([channel]).DeliverAsync(ZoneChanged(), CancellationToken.None);

        Assert.Equal(
            """{"topic":"ninlil","message":"Zone example.com changed"}""",
            Assert.Single(harness.Handler.Requests).Body
        );
    }

    /// <summary>JSON media types escape inserted data before signing the outgoing bytes.</summary>
    [Theory]
    [InlineData(null, "application/json")]
    [InlineData("application/vnd.test+json; profile=notification", "application/vnd.test+json")]
    public async Task Deliver_WithJsonMediaType_EscapesQuotesAndSignsTheRenderedBody(
        string configuredType,
        string expectedMediaType
    )
    {
        using Harness harness = new();
        const string secret = "test-only-signing-secret";
        const string zone = "zone\"\\example.com";
        NotificationChannelEntity channel = CreateChannel("json");
        channel.PayloadTemplate = """{"message":"{{event.zoneName}}"}""";
        channel.PayloadContentType = configuredType;
        channel.HmacSigningSecretEncrypted = harness.Protector.ProtectHmacSigningSecret(secret);

        await harness.Service([channel]).DeliverAsync(ZoneChanged(zone), CancellationToken.None);

        CapturedRequest request = Assert.Single(harness.Handler.Requests);
        using JsonDocument body = JsonDocument.Parse(request.Body);
        Assert.Equal(zone, body.RootElement.GetProperty("message").GetString());
        Assert.Equal(expectedMediaType, request.MediaType);
        Assert.Equal(
            Convert.ToHexStringLower(
                HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(secret),
                    Encoding.UTF8.GetBytes(request.Body)
                )
            ),
            request.Signature
        );
    }

    /// <summary>The default envelope retains its timestamp, event type and camel-case data.</summary>
    [Fact]
    public async Task Deliver_WithoutATemplate_PostsTheEventEnvelope()
    {
        using Harness harness = new();

        await harness
            .Service([CreateChannel("envelope")])
            .DeliverAsync(ZoneChanged(), CancellationToken.None);

        CapturedRequest request = Assert.Single(harness.Handler.Requests);
        using JsonDocument body = JsonDocument.Parse(request.Body);
        Assert.Equal("application/json", request.MediaType);
        Assert.Equal("DnsZoneChanged", body.RootElement.GetProperty("eventType").GetString());
        Assert.True(body.RootElement.GetProperty("deliveredAtUtc").TryGetDateTimeOffset(out _));
        Assert.Equal(
            "example.com",
            body.RootElement.GetProperty("data").GetProperty("zoneName").GetString()
        );
    }

    /// <summary>Each destination receives its selected media type and rendering.</summary>
    [Fact]
    public async Task Deliver_WithTwoTemplates_RendersEachChannelAndUsesItsMediaType()
    {
        using Harness harness = new();
        NotificationChannelEntity json = CreateChannel("json");
        json.PayloadTemplate = """{"zone":"{{event.zoneName}}"}""";
        NotificationChannelEntity plain = CreateChannel("plain");
        plain.PayloadTemplate = "Zone {{event.zoneName}} changed";
        plain.PayloadContentType = "text/plain";

        await harness
            .Service([json, plain])
            .DeliverAsync(ZoneChanged("with\"quote"), CancellationToken.None);

        Assert.Equal(2, harness.Handler.Requests.Count);
        CapturedRequest jsonRequest = Assert.Single(
            harness.Handler.Requests,
            request => request.Path == "/json"
        );
        CapturedRequest plainRequest = Assert.Single(
            harness.Handler.Requests,
            request => request.Path == "/plain"
        );
        Assert.Equal("application/json", jsonRequest.MediaType);
        using JsonDocument body = JsonDocument.Parse(jsonRequest.Body);
        Assert.Equal("with\"quote", body.RootElement.GetProperty("zone").GetString());
        Assert.Equal("text/plain", plainRequest.MediaType);
        Assert.Equal("Zone with\"quote changed", plainRequest.Body);
    }

    /// <summary>Transport errors retain the error category without storing a private URL.</summary>
    [Fact]
    public async Task Deliver_WhenHttpThrows_RecordsOnlyTheTransportCategory()
    {
        using Harness harness = new();
        harness.Handler.Failure = new HttpRequestException(
            HttpRequestError.ConnectionError,
            "private URL"
        );
        await harness
            .Service([CreateChannel("private")])
            .DeliverAsync(ZoneChanged(), CancellationToken.None);

        NotificationDeliveryEntity delivery = Assert.Single(harness.Deliveries.Items);
        Assert.Contains("ConnectionError", delivery.LastErrorMessage);
        Assert.DoesNotContain("private URL", delivery.LastErrorMessage);
    }

    /// <summary>Editing a template between attempts cannot change the body in flight.</summary>
    [Fact]
    public async Task ResumeDueAsync_AfterATemplateEdit_PostsTheStoredPayload()
    {
        using Harness harness = new();
        harness.Handler.StatusCodes.Enqueue(HttpStatusCode.ServiceUnavailable);
        NotificationChannelEntity channel = CreateChannel("retry");
        channel.PayloadTemplate = """{"original":"{{event.zoneName}}"}""";
        NotificationDeliveryService service = harness.Service([channel]);

        await service.DeliverAsync(ZoneChanged(), CancellationToken.None);
        NotificationDeliveryEntity delivery = Assert.Single(harness.Deliveries.Items);
        Assert.Equal(NotificationDeliveryStatusEnum.Pending, delivery.Status);
        Assert.Equal("""{"original":"example.com"}""", delivery.Payload);

        channel.PayloadTemplate = """{"replaced":"{{event.zoneName}}"}""";
        channel.PayloadContentType = "text/plain";
        await service.ResumeDueAsync([delivery], CancellationToken.None);

        Assert.Equal(NotificationDeliveryStatusEnum.Succeeded, delivery.Status);
        Assert.Equal(2, harness.Handler.Requests.Count);
        Assert.Equal("application/json", harness.Handler.Requests.First().MediaType);
        Assert.Equal("text/plain", harness.Handler.Requests.Last().MediaType);
        Assert.All(
            harness.Handler.Requests,
            request => Assert.Equal(delivery.Payload, request.Body)
        );
    }

    /// <summary>Test sends choose the first subscription or a zone change without recording history.</summary>
    [Theory]
    [InlineData(null, "DnsZoneChanged")]
    [InlineData("DnsCacheEvicted", "DnsCacheEvicted")]
    public async Task SendTestAsync_WithOptionalSubscription_SendsExpectedEventAndSavesNothing(
        string subscribedType,
        string expectedType
    )
    {
        using Harness harness = new();
        NotificationChannelEntity channel = CreateChannel("test");
        channel.EventTypeNames = subscribedType is null ? [] : [subscribedType, "DnsZoneChanged"];
        channel.PayloadTemplate = "{{eventType}}";
        channel.PayloadContentType = "text/plain";

        DeliveryAttemptOutcome outcome = await harness
            .Service([])
            .SendTestAsync(channel, CancellationToken.None);

        Assert.True(outcome.Success);
        Assert.Equal(expectedType, Assert.Single(harness.Handler.Requests).Body);
        Assert.Empty(harness.Deliveries.Items);
        Assert.Equal(0, harness.UnitOfWork.SaveChangesCallCount);
    }

    /// <summary>Lease notifications expose the address and identifying fields in the default envelope.</summary>
    [Fact]
    public async Task Deliver_WithADhcpLeaseChange_SendsLeaseDetailsInTheEnvelope()
    {
        using Harness harness = new();
        NotificationChannelEntity channel = CreateChannel("lease");
        channel.EventTypeNames = ["DhcpLeaseChanged"];
        DhcpLeaseChangedEvent domainEvent = new(
            DateTimeOffset.UnixEpoch,
            Guid.NewGuid(),
            DhcpLeaseChangeKindEnum.Granted
        )
        {
            IpAddress = "192.0.2.12",
            ClientIdentifier = "02:00:00:00:00:01",
            HostName = "example.test",
            ScopeName = "Example scope",
            ProtocolVersion = InternetProtocolVersionEnum.IPv4,
        };

        await harness.Service([channel]).DeliverAsync(domainEvent, CancellationToken.None);

        using JsonDocument body = JsonDocument.Parse(Assert.Single(harness.Handler.Requests).Body);
        Assert.Equal("DhcpLeaseChanged", body.RootElement.GetProperty("eventType").GetString());
        JsonElement data = body.RootElement.GetProperty("data");
        Assert.Equal(domainEvent.LeaseId, data.GetProperty("leaseId").GetGuid());
        Assert.Equal("192.0.2.12", data.GetProperty("ipAddress").GetString());
        Assert.Equal("02:00:00:00:00:01", data.GetProperty("clientIdentifier").GetString());
        Assert.Equal("example.test", data.GetProperty("hostName").GetString());
        Assert.Equal("Example scope", data.GetProperty("scopeName").GetString());
        Assert.Equal("IPv4", data.GetProperty("protocolVersion").GetString());
    }

    /// <summary>Presence templates can render the device name, identifier and address.</summary>
    [Fact]
    public async Task Deliver_WithAClientDiscovery_RendersPresenceFieldsInThePayload()
    {
        using Harness harness = new();
        NotificationChannelEntity channel = CreateChannel("presence");
        channel.EventTypeNames = ["ClientDiscovered"];
        channel.PayloadTemplate =
            """{"name":"{{event.displayName}}","identifier":"{{event.clientIdentifier}}","address":"{{event.address}}"}""";
        ClientDiscoveredEvent domainEvent = new(
            DateTimeOffset.UnixEpoch,
            Guid.NewGuid(),
            "example.test",
            "02:00:00:00:00:01",
            "192.0.2.12"
        );

        await harness.Service([channel]).DeliverAsync(domainEvent, CancellationToken.None);

        using JsonDocument body = JsonDocument.Parse(Assert.Single(harness.Handler.Requests).Body);
        Assert.Equal("example.test", body.RootElement.GetProperty("name").GetString());
        Assert.Equal("02:00:00:00:00:01", body.RootElement.GetProperty("identifier").GetString());
        Assert.Equal("192.0.2.12", body.RootElement.GetProperty("address").GetString());
    }

    private static NotificationChannelEntity CreateChannel(string name) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Kind = NotificationChannelKindEnum.Webhook,
            EventTypeNames = ["DnsZoneChanged"],
            TargetUrl = $"https://example.test/{name}",
        };

    private static DnsZoneChangedEvent ZoneChanged(string name = "example.com") =>
        new(DateTimeOffset.UtcNow, Guid.NewGuid(), name);

    /// <summary>Creates the delivery service with in-memory dependencies and HTTP request capture.</summary>
    private sealed class Harness : IDisposable
    {
        /// <summary>Captures outbound webhook requests and supplies fixture responses.</summary>
        public CapturingHandler Handler { get; } = new();

        /// <summary>
        ///     Keeps delivery rows available for assertions against service outcomes.
        /// </summary>
        public FakeNotificationDeliveryRepository Deliveries { get; } = new();

        /// <summary>
        ///     Counts save calls to verify when the service persists its delivery state.
        /// </summary>
        public FakeUnitOfWork UnitOfWork { get; } = new();

        /// <summary>
        ///     Protects fixture credentials with keys that live for the harness lifetime.
        /// </summary>
        public WebhookCredentialProtector Protector { get; } =
            new(new EphemeralDataProtectionProvider());

        private readonly HttpClient client;

        /// <summary>
        ///     Creates an HTTP client that routes every request through the recording handler.
        /// </summary>
        public Harness() => client = new HttpClient(Handler);

        /// <summary>
        ///     Creates a webhook delivery service over the supplied fixed channels and the harness
        ///     dependencies.
        /// </summary>
        public NotificationDeliveryService Service(
            IReadOnlyList<NotificationChannelEntity> channels
        ) =>
            new(
                new FakeNotificationChannelRepository(channels),
                Deliveries,
                UnitOfWork,
                [new WebhookChannelSender(Protector, new FixedHttpClientFactory(client))],
                new StaticOptionsMonitor<NotificationDeliveryOptions>(
                    new NotificationDeliveryOptions()
                ),
                NullLogger<NotificationDeliveryService>.Instance
            );

        /// <summary>Disposes the client and its in-memory handler.</summary>
        public void Dispose() => client.Dispose();
    }

    /// <summary>Routes the sender's named client to the test's in-memory handler.</summary>
    private sealed class FixedHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        /// <summary>Returns the fixture client for the requested name.</summary>
        public HttpClient CreateClient(string name) => client;
    }

    /// <summary>Captures a single outbound request's body, media type and signature.</summary>
    private sealed record CapturedRequest(
        string Path,
        string Body,
        string MediaType,
        string Signature
    );

    /// <summary>Captures requests without opening sockets and serves the configured status codes.</summary>
    private sealed class CapturingHandler : HttpMessageHandler
    {
        /// <summary>Supplies a transport failure before a response is available.</summary>
        public Exception Failure { get; set; }

        /// <summary>Exposes the request details captured for delivery assertions.</summary>
        public ConcurrentQueue<CapturedRequest> Requests { get; } = new();

        /// <summary>Provides queued response status codes, with success as the default.</summary>
        public ConcurrentQueue<HttpStatusCode> StatusCodes { get; } = new();

        /// <summary>
        ///     Records the outbound request and serves a queued response unless a failure is
        ///     configured.
        /// </summary>
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken stoppingToken
        )
        {
            if (Failure is not null)
                throw Failure;
            Requests.Enqueue(
                new CapturedRequest(
                    request.RequestUri.AbsolutePath,
                    await request.Content.ReadAsStringAsync(stoppingToken),
                    request.Content.Headers.ContentType?.MediaType,
                    request.Headers.TryGetValues(
                        WebhookChannelSender.SignatureHeaderName,
                        out IEnumerable<string> values
                    )
                        ? values.Single()
                        : null
                )
            );
            return new HttpResponseMessage(
                StatusCodes.TryDequeue(out HttpStatusCode status) ? status : HttpStatusCode.OK
            );
        }
    }
}
