using System.Text.Json;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Notifications;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.NotificationChannels;

/// <summary>Shows the current event catalog returned to clients choosing alert triggers.</summary>
public sealed class NotificationEventTypesExample : IExamplesProvider<string[]>
{
    /// <inheritdoc />
    public string[] GetExamples() => [.. NotificationEventCatalog.EventTypeNames];
}

/// <summary>Shows both channel kinds in the OpenAPI create operation.</summary>
public sealed class NotificationChannelCreateRequestExample
    : IMultipleExamplesProvider<NotificationChannelCreateRequest>
{
    /// <inheritdoc />
    public IEnumerable<SwaggerExample<NotificationChannelCreateRequest>> GetExamples() =>
        [
            new()
            {
                Name = "Webhook",
                Value = new()
                {
                    Name = "Zone webhook",
                    Kind = NotificationChannelKindEnum.Webhook,
                    TargetUrl = "https://hooks.example.test/zone-changes",
                    EventTypeNames = ["DnsZoneChanged"],
                    AuthMode = WebhookAuthModeEnum.Bearer,
                    AuthCredentials = new() { ["BearerToken"] = "example-token" },
                    EnableHmacSigning = true,
                    PayloadTemplate = """{"message":"Changed zone {{event.zoneName}}"}""",
                    PayloadContentType = "application/json",
                },
            },
            new()
            {
                Name = "Email",
                Value = new()
                {
                    Name = "Device and lease alerts",
                    Kind = NotificationChannelKindEnum.Email,
                    EventTypeNames = ["ClientDiscovered", "DhcpLeaseChanged"],
                    EmailRecipients = ["operator@example.test"],
                    EmailSubjectTemplate = "Ninlil alert for {{event.clientIdentifier}}",
                    EmailBodyTemplate = "<p>{{eventType}} occurred at {{occurredAtUtc}}.</p>",
                },
            },
        ];
}

/// <summary>Shows a complete settings update to an email channel.</summary>
public sealed class NotificationChannelWriteRequestExample
    : IExamplesProvider<NotificationChannelWriteRequest>
{
    /// <inheritdoc />
    public NotificationChannelWriteRequest GetExamples() =>
        new()
        {
            Name = "Device and lease alerts",
            Kind = NotificationChannelKindEnum.Email,
            EventTypeNames = ["ClientWentOffline", "ClientCameOnline", "ClientAddressChanged"],
            EmailRecipients = ["operator@example.test", "dns-team@example.test"],
            EmailSubjectTemplate = "Ninlil alert for {{event.clientIdentifier}}",
            EmailBodyTemplate = "<p>{{eventType}} occurred at {{occurredAtUtc}}.</p>",
            MaxDeliveryAttempts = 2,
        };
}

/// <summary>Shows a merge patch that pauses automatic delivery without clearing other settings.</summary>
public sealed class NotificationChannelPatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <inheritdoc />
    public JsonElement GetExamples() =>
        JsonSerializer.SerializeToElement(new { isDisabled = true });
}

/// <summary>Shows the public channel details returned without secrets.</summary>
public sealed class NotificationChannelDetailExample : IExamplesProvider<NotificationChannelDetail>
{
    /// <inheritdoc />
    public NotificationChannelDetail GetExamples() =>
        new(
            Id: Guid.Parse("6d4afb64-9280-4510-9b48-3266a0304869"),
            Name: "Zone webhook",
            Kind: NotificationChannelKindEnum.Webhook,
            EventTypeNames: ["DnsZoneChanged"],
            TargetUrl: "https://hooks.example.test/zone-changes",
            AuthMode: WebhookAuthModeEnum.Bearer,
            HasHmacSigningSecret: true,
            PayloadTemplate: """{"message":"Changed zone {{event.zoneName}}"}""",
            PayloadContentType: "application/json",
            EmailRecipients: null,
            EmailSubjectTemplate: null,
            EmailBodyTemplate: null,
            MaxDeliveryAttempts: 5,
            IsDisabled: false,
            Comments: null,
            CreatedAtUtc: new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.Zero),
            UpdatedAtUtc: null
        );
}

/// <summary>Shows a successful channel creation with single-use secret fields.</summary>
public sealed class NotificationChannelCreateResponseExample
    : IExamplesProvider<NotificationChannelCreateResponse>
{
    /// <inheritdoc />
    public NotificationChannelCreateResponse GetExamples() =>
        new(
            new NotificationChannelDetailExample().GetExamples(),
            new Dictionary<string, string> { ["BearerToken"] = "example-token" },
            "example-signing-secret"
        );
}

/// <summary>Shows a kind-filtered page of channels.</summary>
public sealed class NotificationChannelPageExample
    : IExamplesProvider<PagedResult<NotificationChannelDetail>>
{
    /// <inheritdoc />
    public PagedResult<NotificationChannelDetail> GetExamples() =>
        new([new NotificationChannelDetailExample().GetExamples()], 0, 50, 1);
}

/// <summary>Shows a channel's paged delivery history and the captured webhook payload.</summary>
public sealed class NotificationDeliveryPageExample
    : IExamplesProvider<PagedResult<NotificationDeliveryDetail>>
{
    /// <inheritdoc />
    public PagedResult<NotificationDeliveryDetail> GetExamples()
    {
        NotificationChannelDetail channel = new NotificationChannelDetailExample().GetExamples();
        DateTimeOffset attempted = channel.CreatedAtUtc.AddMinutes(2);
        return new(
            [
                new(
                    Id: Guid.Parse("f48c2999-06ed-4c20-9a37-e929758a6c6d"),
                    ChannelId: channel.Id,
                    ChannelName: channel.Name,
                    ChannelKind: channel.Kind,
                    EventTypeName: "DnsZoneChanged",
                    Payload: """{"message":"Changed zone example.test"}""",
                    Status: NotificationDeliveryStatusEnum.Succeeded,
                    AttemptCount: 1,
                    MaxAttempts: channel.MaxDeliveryAttempts,
                    LastAttemptedAtUtc: attempted,
                    NextRetryDueUtc: null,
                    LastHttpStatusCode: 204,
                    LastErrorMessage: null,
                    CompletedAtUtc: attempted,
                    CreatedAtUtc: attempted
                ),
            ],
            0,
            50,
            1
        );
    }
}

/// <summary>Shows the outcome of a synthetic test delivered to a webhook.</summary>
public sealed class NotificationTestOutcomeExample : IExamplesProvider<DeliveryAttemptOutcome>
{
    /// <inheritdoc />
    public DeliveryAttemptOutcome GetExamples() =>
        new(Success: true, StatusCode: 204, ErrorMessage: null);
}
