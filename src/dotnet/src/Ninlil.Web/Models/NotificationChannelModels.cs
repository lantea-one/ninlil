using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Defines the common settings and the fields for either a webhook or an email channel.</summary>
public record NotificationChannelWriteRequest
{
    /// <summary>The channel name, unique across channel kinds.</summary>
    public string Name { get; init; }

    /// <summary>The required delivery mechanism. It cannot change after creation.</summary>
    public NotificationChannelKindEnum? Kind { get; init; }

    /// <summary>The event names selected from the notification catalog.</summary>
    public List<string> EventTypeNames { get; init; }

    /// <summary>The webhook's absolute HTTP or HTTPS destination.</summary>
    public string TargetUrl { get; init; }

    /// <summary>The webhook's authentication mode. An omitted mode means no authentication.</summary>
    public WebhookAuthModeEnum? AuthMode { get; init; }

    /// <summary>The webhook's replacement <c>BearerToken</c> or <c>Username</c> and <c>Password</c>.</summary>
    public Dictionary<string, string> AuthCredentials { get; init; }

    /// <summary>The optional webhook body template. An omitted template sends the standard JSON event envelope.</summary>
    public string PayloadTemplate { get; init; }

    /// <summary>The webhook body media type, defaulting to <c>application/json</c>.</summary>
    public string PayloadContentType { get; init; }

    /// <summary>One to twenty recipient addresses for an email channel.</summary>
    public List<string> EmailRecipients { get; init; }

    /// <summary>The email subject template.</summary>
    public string EmailSubjectTemplate { get; init; }

    /// <summary>The email HTML body template.</summary>
    public string EmailBodyTemplate { get; init; }

    /// <summary>The positive attempt limit. Defaults to five for webhooks and two for email.</summary>
    public int? MaxDeliveryAttempts { get; init; }

    /// <summary>Pauses automatic notification delivery.</summary>
    public bool IsDisabled { get; init; }

    /// <summary>Optional operator notes.</summary>
    public string Comments { get; init; }
}

/// <summary>Creates a channel and optionally provisions its webhook signing secret.</summary>
public sealed record NotificationChannelCreateRequest : NotificationChannelWriteRequest
{
    /// <summary>Signs webhook requests with the supplied or generated secret.</summary>
    public bool EnableHmacSigning { get; init; }

    /// <summary>The optional webhook signing secret. If omitted, Ninlil generates it.</summary>
    public string HmacSigningSecret { get; init; }
}

/// <summary>Returns the channel's settings and timestamps without credentials or signing secrets.</summary>
/// <param name="Id">The channel identifier.</param>
/// <param name="Name">The operator-chosen channel name.</param>
/// <param name="Kind">The channel's delivery mechanism.</param>
/// <param name="EventTypeNames">The subscribed event names.</param>
/// <param name="TargetUrl">The target URL for a webhook channel.</param>
/// <param name="AuthMode">The authentication mode for a webhook channel.</param>
/// <param name="HasHmacSigningSecret">Whether webhook signing is enabled.</param>
/// <param name="PayloadTemplate">The optional webhook body template.</param>
/// <param name="PayloadContentType">The webhook body media type, when configured.</param>
/// <param name="EmailRecipients">The recipient addresses for an email channel.</param>
/// <param name="EmailSubjectTemplate">The email subject template.</param>
/// <param name="EmailBodyTemplate">The email HTML body template.</param>
/// <param name="MaxDeliveryAttempts">The limit for attempts of one delivery.</param>
/// <param name="IsDisabled">Whether automatic delivery is paused.</param>
/// <param name="Comments">Optional operator notes.</param>
/// <param name="CreatedAtUtc">The channel creation time.</param>
/// <param name="UpdatedAtUtc">The last modification time, if any.</param>
public sealed record NotificationChannelDetail(
    Guid Id,
    string Name,
    NotificationChannelKindEnum Kind,
    IReadOnlyList<string> EventTypeNames,
    string TargetUrl,
    WebhookAuthModeEnum? AuthMode,
    bool HasHmacSigningSecret,
    string PayloadTemplate,
    string PayloadContentType,
    IReadOnlyList<string> EmailRecipients,
    string EmailSubjectTemplate,
    string EmailBodyTemplate,
    int MaxDeliveryAttempts,
    bool IsDisabled,
    string Comments,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc
);

/// <summary>Returns the created channel and its initial webhook secrets once.</summary>
/// <param name="Channel">The channel's settings without secrets.</param>
/// <param name="AuthCredentials">The outbound credentials supplied at creation, if any.</param>
/// <param name="HmacSigningSecret">The new webhook signing secret, if signing is enabled.</param>
public sealed record NotificationChannelCreateResponse(
    NotificationChannelDetail Channel,
    IReadOnlyDictionary<string, string> AuthCredentials,
    string HmacSigningSecret
);

/// <summary>Returns a stored notification delivery and its latest attempt state.</summary>
/// <param name="Id">The delivery identifier.</param>
/// <param name="ChannelId">The destination channel identifier.</param>
/// <param name="ChannelName">The channel name at the time of delivery.</param>
/// <param name="ChannelKind">The delivery mechanism used for this notification.</param>
/// <param name="EventTypeName">The registered event name.</param>
/// <param name="Payload">The rendered body captured once and reused on retries.</param>
/// <param name="Status">The current delivery state.</param>
/// <param name="AttemptCount">The attempts made so far.</param>
/// <param name="MaxAttempts">The attempt limit at the time the delivery was created.</param>
/// <param name="LastAttemptedAtUtc">The last attempt time, if any.</param>
/// <param name="NextRetryDueUtc">When the pending delivery next attempts delivery, if applicable.</param>
/// <param name="LastHttpStatusCode">The receiver's latest HTTP status, when applicable.</param>
/// <param name="LastErrorMessage">The last failure, if any.</param>
/// <param name="CompletedAtUtc">The time a final status was reached, if any.</param>
/// <param name="CreatedAtUtc">The time the delivery entered the history.</param>
public sealed record NotificationDeliveryDetail(
    Guid Id,
    Guid ChannelId,
    string ChannelName,
    NotificationChannelKindEnum ChannelKind,
    string EventTypeName,
    string Payload,
    NotificationDeliveryStatusEnum Status,
    int AttemptCount,
    int MaxAttempts,
    DateTimeOffset? LastAttemptedAtUtc,
    DateTimeOffset? NextRetryDueUtc,
    int? LastHttpStatusCode,
    string LastErrorMessage,
    DateTimeOffset? CompletedAtUtc,
    DateTimeOffset CreatedAtUtc
);
