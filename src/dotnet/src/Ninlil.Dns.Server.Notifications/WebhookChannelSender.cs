using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     Renders webhook payloads for the notification service and sends them by HTTP POST.
///     The sender authenticates each request with the channel credentials and can sign its body.
/// </summary>
/// <param name="credentialProtector">Decrypts stored webhook credentials and signing secrets.</param>
/// <param name="httpClientFactory">Creates the named outbound webhook client.</param>
public sealed class WebhookChannelSender(
    WebhookCredentialProtector credentialProtector,
    IHttpClientFactory httpClientFactory
) : INotificationChannelSender
{
    /// <summary>
    ///     This constant contains the name of the outbound <see cref="HttpClient" /> registered with
    ///     <see cref="IHttpClientFactory" />.
    /// </summary>
    public const string HttpClientName = WebhookIdentifiers.HttpClientName;

    /// <summary>
    ///     This constant contains the header that carries a subscription's HMAC-SHA256 payload
    ///     signature: the lowercase hexadecimal digest of the request body, keyed with the UTF-8
    ///     bytes of the decrypted signing secret. A receiver uses it to check that the payload came
    ///     from this server.
    /// </summary>
    public const string SignatureHeaderName = "X-Ninlil-Signature";

    /// <summary>
    ///     This field contains the JSON options every payload is serialized with: the web
    ///     defaults, so property names are camelCase like the REST API's JSON.
    /// </summary>
    private static readonly JsonSerializerOptions PayloadSerializerOptions = new(
        JsonSerializerDefaults.Web
    );

    /// <inheritdoc />
    public NotificationChannelKindEnum Kind => NotificationChannelKindEnum.Webhook;

    /// <inheritdoc />
    public string Render(
        NotificationChannelEntity channel,
        IDnsServerEvent domainEvent,
        string eventTypeName
    )
    {
        if (string.IsNullOrEmpty(channel.PayloadTemplate))
            return BuildPayload(domainEvent, eventTypeName);

        NotificationTemplateEscapeMode mode = NotificationTemplateEscapeMode.None;
        if (TryGetContentType(channel, out MediaTypeHeaderValue contentType))
        {
            string mediaType = contentType.MediaType;
            if (
                mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
            )
                mode = NotificationTemplateEscapeMode.Json;
        }

        return NotificationTemplateRenderer.Render(
            channel.PayloadTemplate,
            domainEvent,
            eventTypeName,
            mode
        );
    }

    /// <summary>
    ///     Resolves the configured media type and uses UTF-8 to match the bytes sent and signed.
    /// </summary>
    private static bool TryGetContentType(
        NotificationChannelEntity channel,
        out MediaTypeHeaderValue contentType
    )
    {
        string value = string.IsNullOrWhiteSpace(channel.PayloadContentType)
            ? "application/json"
            : channel.PayloadContentType;
        if (!MediaTypeHeaderValue.TryParse(value, out contentType))
            return false;

        contentType.CharSet = Encoding.UTF8.WebName;
        return true;
    }

    /// <summary>
    ///     This method makes one HTTP delivery attempt to the target URL of
    ///     <paramref name="channel" />, used for both first attempts and retries. The auth
    ///     header and signature are built on every call, so a credential rotated between two
    ///     attempts is used by the next one. Transport failures, timeouts and non-2xx responses
    ///     are returned in the <see cref="DeliveryAttemptOutcome" />, and so is a credential or
    ///     signing secret that cannot be decrypted (the key ring that wrote it is gone), as a
    ///     permanent failure with no request sent. Cancellation through
    ///     <paramref name="stoppingToken" /> propagates. It touches no repository, so several
    ///     calls may run at once.
    /// </summary>
    public async Task<DeliveryAttemptOutcome> SendAsync(
        NotificationChannelEntity channel,
        string payload,
        CancellationToken stoppingToken
    )
    {
        if (!TryGetContentType(channel, out MediaTypeHeaderValue contentType))
            return new DeliveryAttemptOutcome(
                false,
                null,
                "The webhook payload content type is invalid.",
                IsPermanent: true
            );

        AuthenticationHeaderValue authHeader;
        string signature;

        try
        {
            authHeader = BuildAuthHeader(channel);
            signature = BuildSignature(channel, payload);
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            return new DeliveryAttemptOutcome(
                false,
                null,
                "The subscription's credentials or signing secret cannot be decrypted (the key ring changed); re-enter them and recreate the subscription if it signs.",
                IsPermanent: true
            );
        }

        HttpClient httpClient = httpClientFactory.CreateClient(HttpClientName);

        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, channel.TargetUrl)
            {
                Content = new StringContent(payload, Encoding.UTF8, contentType),
            };

            if (authHeader is not null)
                request.Headers.Authorization = authHeader;

            if (signature is not null)
                request.Headers.Add(SignatureHeaderName, signature);

            using HttpResponseMessage response = await httpClient.SendAsync(request, stoppingToken);

            if (response.IsSuccessStatusCode)
                return new DeliveryAttemptOutcome(true, (int)response.StatusCode, null);

            return new DeliveryAttemptOutcome(
                false,
                (int)response.StatusCode,
                $"received non-success status {(int)response.StatusCode}"
            );
        }
        // An HttpClient timeout also surfaces as an OperationCanceledException, but the stopping
        // token is not cancelled then: that is a failed attempt to record, not a shutdown.
        catch (Exception exception)
            when (exception is not OperationCanceledException
                || !stoppingToken.IsCancellationRequested
            )
        {
            // Exception messages can include a private URL or credentials. Only expose the
            // transport category to callers, delivery history and logs.
            string reason = exception switch
            {
                OperationCanceledException => "The webhook request timed out.",
                HttpRequestException requestError =>
                    $"Webhook request failed ({requestError.HttpRequestError}).",
                _ => "The webhook request failed.",
            };
            return new DeliveryAttemptOutcome(false, null, reason);
        }
    }

    /// <summary>
    ///     This method builds the outbound <c>Authorization</c> header value for a subscription,
    ///     decrypting its stored credentials, or returns <see langword="null" /> when its
    ///     <c>AuthMode</c> is <c>None</c> or no credentials are stored.
    /// </summary>
    private AuthenticationHeaderValue BuildAuthHeader(NotificationChannelEntity subscription)
    {
        if (
            subscription.AuthMode is null or WebhookAuthModeEnum.None
            || subscription.AuthCredentialsEncrypted is null
        )
            return null;

        string credentialsJson = credentialProtector.UnprotectAuthCredentials(
            subscription.AuthCredentialsEncrypted
        );
        Dictionary<string, string> credentials = JsonSerializer.Deserialize<
            Dictionary<string, string>
        >(credentialsJson);

        return subscription.AuthMode switch
        {
            WebhookAuthModeEnum.Bearer => new AuthenticationHeaderValue(
                "Bearer",
                credentials.GetValueOrDefault("BearerToken")
            ),
            WebhookAuthModeEnum.Basic => new AuthenticationHeaderValue(
                "Basic",
                Convert.ToBase64String(
                    Encoding.UTF8.GetBytes(
                        $"{credentials.GetValueOrDefault("Username")}:{credentials.GetValueOrDefault("Password")}"
                    )
                )
            ),
            _ => null,
        };
    }

    /// <summary>
    ///     This method computes the HMAC-SHA256 signature of the request body (see
    ///     <see cref="SignatureHeaderName" />), or returns <see langword="null" /> when the
    ///     subscription has no signing secret.
    /// </summary>
    private string BuildSignature(NotificationChannelEntity subscription, string body)
    {
        if (subscription.HmacSigningSecretEncrypted is null)
            return null;

        string secret = credentialProtector.UnprotectHmacSigningSecret(
            subscription.HmacSigningSecretEncrypted
        );

        byte[] hash = HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes(body)
        );

        return Convert.ToHexStringLower(hash);
    }

    /// <summary>
    ///     This method builds an event's JSON payload:
    ///     <c>{"eventType":"...","deliveredAtUtc":"...","data":{...}}</c>, where <c>data</c> holds
    ///     the event's fields. The payload is built once and saved with the delivery, so
    ///     <c>deliveredAtUtc</c> is the time of the first attempt, also on retries. The event's
    ///     runtime <see cref="Type" /> is passed to <see cref="JsonSerializer" />: serializing
    ///     through the <see cref="IDnsServerEvent" /> interface type would write only the
    ///     interface's properties, of which there are none.
    /// </summary>
    private static string BuildPayload(IDnsServerEvent domainEvent, string eventTypeName)
    {
        JsonNode dataNode = JsonSerializer.SerializeToNode(
            domainEvent,
            domainEvent.GetType(),
            PayloadSerializerOptions
        );

        JsonObject envelope = new()
        {
            ["eventType"] = eventTypeName,
            ["deliveredAtUtc"] = DateTimeOffset.UtcNow,
            ["data"] = dataNode,
        };

        return envelope.ToJsonString(PayloadSerializerOptions);
    }
}
