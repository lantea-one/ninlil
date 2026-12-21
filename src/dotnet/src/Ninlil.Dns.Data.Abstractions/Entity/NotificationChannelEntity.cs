using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Entity;

/// <summary>
///     Defines an operator-managed webhook or e-mail destination. The notification engine
///     selects channels by event type and records each delivery as a
///     <see cref="NotificationDeliveryEntity" />.
/// </summary>
public class NotificationChannelEntity : AuditableEntityBase
{
    /// <summary>
    ///     This property contains the operator-chosen, unique name of this channel.
    /// </summary>
    public string Name { get; set; }

    /// <summary>The delivery mechanism and the applicable channel settings.</summary>
    public NotificationChannelKindEnum Kind { get; set; } = NotificationChannelKindEnum.Webhook;

    /// <summary>
    ///     This property contains the absolute URL every matching event is POSTed to.
    /// </summary>
    public string TargetUrl { get; set; }

    /// <summary>
    ///     This property contains the event types this channel wants, by their name in
    ///     <c>Server.Core.Events.Broker.DnsServerEventTypeRegistry</c> (for example
    ///     <c>"DnsZoneChanged"</c>). They are plain strings because this project sits below the
    ///     <c>Server.*</c> projects and cannot reference them; <see cref="ZoneEntity.TsigKeyName" /> is
    ///     a string reference for a similar reason.
    /// </summary>
    public List<string> EventTypeNames { get; set; } = [];

    /// <summary>
    ///     This property contains the authentication mode, if any, of the delivery POST.
    /// </summary>
    public WebhookAuthModeEnum? AuthMode { get; set; }

    /// <summary>
    ///     This property contains the delivery credentials, encrypted at rest with
    ///     <c>IDataProtector</c>, as <see cref="CloudDnsProviderCredentialEntity.CredentialsEncrypted" />
    ///     is. The plaintext is a small JSON object whose keys depend on <see cref="AuthMode" />
    ///     (<c>{"BearerToken":"..."}</c> for <c>Bearer</c>, <c>{"Username":"...","Password":"..."}</c>
    ///     for <c>Basic</c>), or <see langword="null" /> when <see cref="AuthMode" /> is <c>None</c>.
    /// </summary>
    public string AuthCredentialsEncrypted { get; set; }

    /// <summary>
    ///     This property contains the optional HMAC payload-signing secret, encrypted at rest with
    ///     <c>IDataProtector</c>, or <see langword="null" /> when payloads are not signed. The
    ///     delivery engine computes the signature over the request body at delivery time.
    /// </summary>
    public string HmacSigningSecretEncrypted { get; set; }

    /// <summary>The optional template that renders the webhook request body.</summary>
    public string PayloadTemplate { get; set; }

    /// <summary>The content type of the rendered webhook request body.</summary>
    public string PayloadContentType { get; set; }

    /// <summary>The destination addresses for an e-mail channel.</summary>
    public List<string> EmailRecipients { get; set; }

    /// <summary>The template that renders the e-mail subject.</summary>
    public string EmailSubjectTemplate { get; set; }

    /// <summary>The template that renders the e-mail body.</summary>
    public string EmailBodyTemplate { get; set; }

    /// <summary>
    ///     This property contains the maximum number of delivery attempts per event. When they are
    ///     used up, the delivery is dead-lettered
    ///     (<see cref="Common.Enum.NotificationDeliveryStatusEnum.DeadLettered" />).
    /// </summary>
    public int MaxDeliveryAttempts { get; set; } = 5;

    /// <summary>
    ///     This property indicates whether this channel is disabled. A disabled channel is
    ///     kept but never delivered to.
    /// </summary>
    public bool IsDisabled { get; set; }

    /// <summary>
    ///     This property contains free-form operator notes about this channel.
    /// </summary>
    public string Comments { get; set; }
}
