using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Notifications;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Fixtures;

/// <summary>
///     Seeds webhook secrets under the original Data Protection purposes and checks the migrated
///     channel against an in-memory receiver. The receiver has no network transport.
/// </summary>
internal sealed class MigratedWebhook
{
    private const string SigningKey = "sample-signing-key";
    private readonly EphemeralDataProtectionProvider provider = new();

    /// <summary>Uses fixed purpose strings so a change to the sender cannot change the fixture too.</summary>
    public MigratedWebhook()
    {
        Credentials = provider
            .CreateProtector("Ninlil.Dns.Server.Webhooks.AuthCredentials")
            .Protect("""{"BearerToken":"sample-token"}""");
        SigningSecret = provider
            .CreateProtector("Ninlil.Dns.Server.Webhooks.HmacSigningSecret")
            .Protect(SigningKey);
    }

    /// <summary>The encrypted authentication JSON to insert in the subscription.</summary>
    public string Credentials { get; }

    /// <summary>The encrypted signing key to insert in the subscription.</summary>
    public string SigningSecret { get; }

    /// <summary>Checks that the saved event, authentication and signature still work together.</summary>
    public async Task AssertDeliveryAsync(NotificationChannelEntity channel)
    {
        Assert.False(channel.IsDisabled);
        string eventName = Assert.Single(channel.EventTypeNames);
        Assert.Equal("DnsZoneChanged", eventName);
        Assert.True(NotificationEventCatalog.IsDeliverable(eventName));
        Assert.Equal(Credentials, channel.AuthCredentialsEncrypted);
        Assert.Equal(SigningSecret, channel.HmacSigningSecretEncrypted);

        using Receiver receiver = new();
        using HttpClient client = new(receiver, disposeHandler: false);
        WebhookChannelSender sender = new(
            new WebhookCredentialProtector(provider),
            new ClientFactory(client)
        );
        DnsZoneChangedEvent sample = new(DateTimeOffset.UnixEpoch, Guid.Empty, "example.test");
        string payload = sender.Render(channel, sample, eventName);
        DeliveryAttemptOutcome result = await sender.SendAsync(
            channel,
            payload,
            CancellationToken.None
        );

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(new Uri(channel.TargetUrl), receiver.Destination);
        Assert.Equal("Bearer sample-token", receiver.Authorization);
        using JsonDocument body = JsonDocument.Parse(receiver.Body);
        Assert.Equal(eventName, body.RootElement.GetProperty("eventType").GetString());
        Assert.Equal(
            "example.test",
            body.RootElement.GetProperty("data").GetProperty("zoneName").GetString()
        );
        byte[] digest = HMACSHA256.HashData(Encoding.UTF8.GetBytes(SigningKey), receiver.Body);
        Assert.Equal(Convert.ToHexStringLower(digest), receiver.Signature);
    }

    /// <summary>Routes the named client to the in-memory receiver.</summary>
    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    {
        /// <inheritdoc />
        public HttpClient CreateClient(string name) => client;
    }

    /// <summary>Captures the bytes and headers that the webhook destination receives.</summary>
    private sealed class Receiver : HttpMessageHandler
    {
        /// <summary>The requested URL.</summary>
        public Uri Destination { get; private set; }

        /// <summary>The authorization scheme and value.</summary>
        public string Authorization { get; private set; }

        /// <summary>The supplied signature in lowercase hex.</summary>
        public string Signature { get; private set; }

        /// <summary>The exact bytes covered by the signature.</summary>
        public byte[] Body { get; private set; }

        /// <inheritdoc />
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken stoppingToken
        )
        {
            Destination = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            Signature = request.Headers.GetValues("X-Ninlil-Signature").Single();
            Body = await request.Content.ReadAsByteArrayAsync(stoppingToken);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
