using System.Net.Http.Headers;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Notifications;
using Ninlil.Web.Examples.NotificationChannels;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Routing;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Manages webhook and email notification channels, pages through delivery history and sends
///     synthetic test notifications. Outbound credentials and signing secrets are encrypted before storage.
/// </summary>
/// <param name="channels">Reads and writes channel settings.</param>
/// <param name="deliveries">Reads stored delivery history.</param>
/// <param name="unitOfWork">Commits channel changes.</param>
/// <param name="credentialProtector">Protects webhook authentication credentials and signing secrets.</param>
/// <param name="deliveryService">Sends a test message through the configured channel sender.</param>
[ApiController]
[Route("api/notification-channels")]
public sealed class NotificationChannelsController(
    INotificationChannelRepository channels,
    INotificationDeliveryRepository deliveries,
    IUnitOfWork unitOfWork,
    WebhookCredentialProtector credentialProtector,
    NotificationDeliveryService deliveryService
) : ControllerBase
{
    private const string DefaultContentType = "application/json";

    /// <summary>Lists channels without secrets, optionally restricting the results to one kind.</summary>
    [HttpGet]
    [ReadFromReplica]
    [RequirePermission("notifications:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(NotificationChannelPageExample))]
    public async Task<ActionResult<PagedResult<NotificationChannelDetail>>> List(
        [FromQuery] NotificationChannelKindEnum? kind,
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    )
    {
        (int skip, int take) = (pagination ?? new PaginationQuery()).Normalize();
        IReadOnlyList<NotificationChannelEntity> page = await channels.SearchAsync(
            skip,
            take,
            kind,
            stoppingToken
        );
        int totalCount = await channels.CountAsync(kind, stoppingToken);
        return Ok(
            new PagedResult<NotificationChannelDetail>(
                [.. page.Select(ToDetail)],
                skip,
                take,
                totalCount
            )
        );
    }

    /// <summary>Lists the event names accepted when creating or editing a channel.</summary>
    [HttpGet("event-types")]
    [RequirePermission("notifications:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(NotificationEventTypesExample))]
    public ActionResult<string[]> EventTypes() =>
        Ok(NotificationEventCatalog.EventTypeNames.ToArray());

    /// <summary>Reads one channel without credentials or its signing secret.</summary>
    [HttpGet("{id:guid}")]
    [ReadFromReplica]
    [RequirePermission("notifications:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(NotificationChannelDetailExample))]
    public async Task<ActionResult<NotificationChannelDetail>> Get(
        Guid id,
        CancellationToken stoppingToken
    ) => Ok(ToDetail(await FindAsync(id, stoppingToken)));

    /// <summary>Creates a channel and returns its initial outbound webhook secrets, if any.</summary>
    [HttpPost]
    [RequirePermission("notifications:write")]
    [SwaggerRequestExample(
        typeof(NotificationChannelCreateRequest),
        typeof(NotificationChannelCreateRequestExample)
    )]
    [SwaggerResponseExample(
        StatusCodes.Status201Created,
        typeof(NotificationChannelCreateResponseExample)
    )]
    public async Task<ActionResult<NotificationChannelCreateResponse>> Create(
        NotificationChannelCreateRequest request,
        CancellationToken stoppingToken
    )
    {
        NotificationChannelKindEnum kind = RequireKind(request?.Kind);
        if (
            kind == NotificationChannelKindEnum.Email
            && (request.EnableHmacSigning || request.HmacSigningSecret is not null)
        )
            throw new ValidationException("An email channel cannot configure webhook signing.");
        if (!request.EnableHmacSigning && request.HmacSigningSecret is not null)
            throw new ValidationException("'hmacSigningSecret' requires 'enableHmacSigning'.");

        NotificationChannelEntity channel = new()
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };
        await ApplyAsync(channel, request, keepCredentials: false, stoppingToken);

        string signingSecret = null;
        if (request.EnableHmacSigning)
        {
            signingSecret = string.IsNullOrWhiteSpace(request.HmacSigningSecret)
                ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
                : request.HmacSigningSecret;
            channel.HmacSigningSecretEncrypted = credentialProtector.ProtectHmacSigningSecret(
                signingSecret
            );
        }

        await channels.AddAsync(channel, stoppingToken);
        await unitOfWork.SaveChangesAsync(stoppingToken);
        return CreatedAtAction(
            nameof(Get),
            new { id = channel.Id },
            new NotificationChannelCreateResponse(
                ToDetail(channel),
                channel.AuthCredentialsEncrypted is null ? null : request.AuthCredentials,
                signingSecret
            )
        );
    }

    /// <summary>
    ///     Replaces channel settings and webhook authentication credentials. The kind and HMAC
    ///     signing secret are immutable.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission("notifications:write")]
    [SwaggerRequestExample(
        typeof(NotificationChannelWriteRequest),
        typeof(NotificationChannelWriteRequestExample)
    )]
    public async Task<IActionResult> Replace(
        Guid id,
        NotificationChannelWriteRequest request,
        CancellationToken stoppingToken
    )
    {
        NotificationChannelEntity channel = await FindAsync(id, stoppingToken);
        await ApplyAsync(channel, request, keepCredentials: false, stoppingToken);
        await SaveUpdateAsync(channel, stoppingToken);
        return NoContent();
    }

    /// <summary>
    ///     Updates the fields present in a JSON merge patch. Webhook authentication credentials
    ///     can be retained when the destination and auth mode stay the same.
    /// </summary>
    [HttpPatch("{id:guid}")]
    [RequirePermission("notifications:write")]
    [SwaggerRequestExample(typeof(JsonElement), typeof(NotificationChannelPatchRequestExample))]
    public async Task<IActionResult> Patch(
        Guid id,
        [FromBody] JsonElement patch,
        CancellationToken stoppingToken
    )
    {
        NotificationChannelEntity channel = await FindAsync(id, stoppingToken);
        if (patch.ValueKind != JsonValueKind.Object)
            throw new ValidationException("The merge patch must be a JSON object.");
        if (
            patch.TryGetMergePatchField("hmacSigningSecret", out _)
            || patch.TryGetMergePatchField("enableHmacSigning", out _)
        )
            throw new ValidationException(
                "Delete and recreate the channel to change its webhook signing secret."
            );

        NotificationChannelWriteRequest request = new()
        {
            Kind = PatchEnum<NotificationChannelKindEnum>(patch, "kind", channel.Kind),
            Name = PatchValue(patch, "name", channel.Name),
            EventTypeNames = PatchValue(patch, "eventTypeNames", channel.EventTypeNames),
            TargetUrl = PatchValue(patch, "targetUrl", channel.TargetUrl),
            AuthMode = PatchEnum(patch, "authMode", channel.AuthMode),
            AuthCredentials = PatchValue<Dictionary<string, string>>(
                patch,
                "authCredentials",
                null
            ),
            PayloadTemplate = PatchValue(patch, "payloadTemplate", channel.PayloadTemplate),
            PayloadContentType = PatchValue(
                patch,
                "payloadContentType",
                channel.PayloadContentType
            ),
            EmailRecipients = PatchValue(patch, "emailRecipients", channel.EmailRecipients),
            EmailSubjectTemplate = PatchValue(
                patch,
                "emailSubjectTemplate",
                channel.EmailSubjectTemplate
            ),
            EmailBodyTemplate = PatchValue(patch, "emailBodyTemplate", channel.EmailBodyTemplate),
            MaxDeliveryAttempts = PatchValue<int>(
                patch,
                "maxDeliveryAttempts",
                channel.MaxDeliveryAttempts
            ),
            IsDisabled = PatchValue(patch, "isDisabled", channel.IsDisabled),
            Comments = PatchValue(patch, "comments", channel.Comments),
        };
        await ApplyAsync(
            channel,
            request,
            !patch.TryGetMergePatchField("authCredentials", out _),
            stoppingToken
        );
        await SaveUpdateAsync(channel, stoppingToken);
        return NoContent();
    }

    /// <summary>Deletes the channel with the given ID.</summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission("notifications:write")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken stoppingToken)
    {
        channels.Remove(await FindAsync(id, stoppingToken));
        await unitOfWork.SaveChangesAsync(stoppingToken);
        return NoContent();
    }

    /// <summary>Lists one channel's recorded deliveries, newest first.</summary>
    [HttpGet("{id:guid}/deliveries")]
    [ReadFromReplica]
    [RequirePermission("notifications:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(NotificationDeliveryPageExample))]
    public async Task<ActionResult<PagedResult<NotificationDeliveryDetail>>> ListDeliveries(
        Guid id,
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    )
    {
        await FindAsync(id, stoppingToken);
        (int skip, int take) = (pagination ?? new PaginationQuery()).Normalize();
        IReadOnlyList<NotificationDeliveryEntity> page = await deliveries.SearchByChannelIdAsync(
            id,
            skip,
            take,
            stoppingToken
        );
        int totalCount = await deliveries.CountByChannelIdAsync(id, stoppingToken);
        return Ok(
            new PagedResult<NotificationDeliveryDetail>(
                [.. page.Select(ToDeliveryDetail)],
                skip,
                take,
                totalCount
            )
        );
    }

    /// <summary>
    ///     Sends a synthetic notification once to the saved destination and returns the outcome.
    ///     A test can run against a disabled channel, leaves no delivery history and never retries.
    /// </summary>
    [HttpPost("{id:guid}/test")]
    [RequirePermission("notifications:write")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(NotificationTestOutcomeExample))]
    public async Task<ActionResult<DeliveryAttemptOutcome>> SendTest(
        Guid id,
        CancellationToken stoppingToken
    )
    {
        NotificationChannelEntity channel = await FindAsync(id, stoppingToken);
        return Ok(await deliveryService.SendTestAsync(channel, stoppingToken));
    }

    private async Task<NotificationChannelEntity> FindAsync(
        Guid id,
        CancellationToken stoppingToken
    ) =>
        await channels.GetByIdAsync(id, stoppingToken)
        ?? throw new NotFoundException("NotificationChannel", id.ToString());

    private async Task SaveUpdateAsync(
        NotificationChannelEntity channel,
        CancellationToken stoppingToken
    )
    {
        channel.UpdatedAtUtc = DateTimeOffset.UtcNow;
        channels.Update(channel);
        await unitOfWork.SaveChangesAsync(stoppingToken);
    }

    private async Task ApplyAsync(
        NotificationChannelEntity channel,
        NotificationChannelWriteRequest request,
        bool keepCredentials,
        CancellationToken stoppingToken
    )
    {
        NotificationChannelKindEnum kind = RequireKind(request?.Kind);
        if (kind != channel.Kind)
            throw new ValidationException("'kind' cannot change after a channel is created.");
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 255)
            throw new ValidationException(
                "'name' is required and must be 255 characters or fewer."
            );
        if (request.Comments?.Length > 4096)
            throw new ValidationException("'comments' must be 4096 characters or fewer.");

        if (request.EventTypeNames is not { Count: > 0 })
            throw new ValidationException(
                "'eventTypeNames' must contain at least one event type name."
            );
        foreach (string name in request.EventTypeNames)
        {
            if (!NotificationEventCatalog.IsDeliverable(name))
                throw new ValidationException(
                    $"'{name}' is not an event type notifications deliver. Accepted: {string.Join(", ", NotificationEventCatalog.EventTypeNames)}."
                );
        }

        int attempts =
            request.MaxDeliveryAttempts ?? (kind == NotificationChannelKindEnum.Email ? 2 : 5);
        if (attempts <= 0)
            throw new ValidationException("'maxDeliveryAttempts' must be greater than zero.");
        if (kind == NotificationChannelKindEnum.Email && attempts > 2)
            throw new ValidationException(
                "'maxDeliveryAttempts' must be at most 2 for email channels."
            );

        NotificationChannelEntity named = await channels.FindByNameAsync(
            request.Name,
            stoppingToken
        );
        if (named is not null && named.Id != channel.Id)
            throw new ConflictException(
                $"A notification channel named '{request.Name}' already exists."
            );

        if (kind == NotificationChannelKindEnum.Webhook)
            ApplyWebhook(channel, request, keepCredentials);
        else
            ApplyEmail(channel, request);

        channel.Name = request.Name;
        channel.EventTypeNames = [.. request.EventTypeNames.Distinct(StringComparer.Ordinal)];
        channel.MaxDeliveryAttempts = attempts;
        channel.IsDisabled = request.IsDisabled;
        channel.Comments = request.Comments;
    }

    private void ApplyWebhook(
        NotificationChannelEntity channel,
        NotificationChannelWriteRequest request,
        bool keepCredentials
    )
    {
        if (
            request.EmailRecipients is not null
            || request.EmailSubjectTemplate is not null
            || request.EmailBodyTemplate is not null
        )
            throw new ValidationException("A webhook channel cannot configure email settings.");
        if (
            request.TargetUrl is not { Length: > 0 and <= 2048 }
            || !Uri.TryCreate(request.TargetUrl, UriKind.Absolute, out Uri target)
            || (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(target.Host)
            || target.UserInfo.Length != 0
        )
            throw new ValidationException(
                "'targetUrl' must be an absolute HTTP or HTTPS URL without embedded credentials (2048 characters maximum)."
            );

        if (
            !MediaTypeHeaderValue.TryParse(
                request.PayloadContentType ?? DefaultContentType,
                out MediaTypeHeaderValue contentType
            )
        )
            throw new ValidationException("'payloadContentType' must be a valid media type.");
        string mediaType = contentType.MediaType;
        NotificationTemplateEscapeMode escape =
            mediaType.Equals(DefaultContentType, StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase)
                ? NotificationTemplateEscapeMode.Json
                : NotificationTemplateEscapeMode.None;
        ValidateTemplate(request.PayloadTemplate, "payloadTemplate", escape);

        WebhookAuthModeEnum mode = request.AuthMode ?? WebhookAuthModeEnum.None;
        string protectedCredentials = null;
        if (mode == WebhookAuthModeEnum.None)
        {
            if (request.AuthCredentials is not null)
                throw new ValidationException(
                    "'authCredentials' requires a webhook authentication mode."
                );
        }
        else if (keepCredentials)
        {
            // A URL edit must not redirect saved Basic or Bearer credentials to another endpoint.
            if (
                mode != channel.AuthMode
                || !string.Equals(request.TargetUrl, channel.TargetUrl, StringComparison.Ordinal)
                || string.IsNullOrEmpty(channel.AuthCredentialsEncrypted)
            )
                throw new ValidationException(
                    "Supply new 'authCredentials' when changing an authenticated webhook's target URL or auth mode."
                );
            protectedCredentials = channel.AuthCredentialsEncrypted;
        }
        else
        {
            ValidateCredentials(mode, request.AuthCredentials);
            protectedCredentials = credentialProtector.ProtectAuthCredentials(
                JsonSerializer.Serialize(request.AuthCredentials)
            );
        }

        channel.TargetUrl = request.TargetUrl;
        channel.AuthMode = mode;
        channel.AuthCredentialsEncrypted = protectedCredentials;
        channel.PayloadTemplate = request.PayloadTemplate;
        channel.PayloadContentType = request.PayloadContentType;
    }

    private static void ApplyEmail(
        NotificationChannelEntity channel,
        NotificationChannelWriteRequest request
    )
    {
        if (
            request.TargetUrl is not null
            || request.AuthMode is not null
            || request.AuthCredentials is not null
            || request.PayloadTemplate is not null
            || request.PayloadContentType is not null
        )
            throw new ValidationException("An email channel cannot configure webhook settings.");

        if (request.EmailRecipients is not { Count: >= 1 and <= 20 })
            throw new ValidationException(
                "'emailRecipients' must contain 1 to 20 email addresses."
            );
        List<string> recipients = [];
        foreach (string recipient in request.EmailRecipients)
        {
            if (
                string.IsNullOrWhiteSpace(recipient)
                || !MailAddress.TryCreate(recipient, out MailAddress address)
            )
                throw new ValidationException(
                    "'emailRecipients' must contain valid email addresses."
                );
            recipients.Add(address.Address);
        }
        if (
            string.IsNullOrWhiteSpace(request.EmailSubjectTemplate)
            || string.IsNullOrWhiteSpace(request.EmailBodyTemplate)
        )
            throw new ValidationException(
                "'emailSubjectTemplate' and 'emailBodyTemplate' are required."
            );

        ValidateTemplate(
            request.EmailSubjectTemplate,
            "emailSubjectTemplate",
            NotificationTemplateEscapeMode.None
        );
        ValidateTemplate(
            request.EmailBodyTemplate,
            "emailBodyTemplate",
            NotificationTemplateEscapeMode.Html
        );
        channel.EmailRecipients = recipients;
        channel.EmailSubjectTemplate = request.EmailSubjectTemplate;
        channel.EmailBodyTemplate = request.EmailBodyTemplate;
    }

    private static NotificationChannelKindEnum RequireKind(NotificationChannelKindEnum? kind) =>
        kind is NotificationChannelKindEnum.Webhook or NotificationChannelKindEnum.Email
            ? kind.Value
            : throw new ValidationException("'kind' is required and must be 'Webhook' or 'Email'.");

    private static void ValidateTemplate(
        string template,
        string field,
        NotificationTemplateEscapeMode escape
    )
    {
        if (template is null)
            return;
        IReadOnlyList<string> unknown = NotificationTemplateRenderer.Validate(template, escape);
        if (unknown.Count > 0)
            throw new ValidationException(
                $"'{field}' contains unknown placeholders: {string.Join(", ", unknown)}."
            );
    }

    private static void ValidateCredentials(
        WebhookAuthModeEnum mode,
        Dictionary<string, string> credentials
    )
    {
        if (
            mode == WebhookAuthModeEnum.Bearer
            && credentials is { Count: 1 }
            && credentials.TryGetValue("BearerToken", out string token)
            && !string.IsNullOrWhiteSpace(token)
        )
            return;
        if (
            mode == WebhookAuthModeEnum.Basic
            && credentials is { Count: 2 }
            && credentials.TryGetValue("Username", out string username)
            && !string.IsNullOrWhiteSpace(username)
            && credentials.TryGetValue("Password", out string password)
            && !string.IsNullOrWhiteSpace(password)
        )
            return;
        throw new ValidationException(
            "'authCredentials' must provide a non-empty 'BearerToken' for Bearer mode or a 'Username' and 'Password' for Basic mode."
        );
    }

    private static T PatchValue<T>(JsonElement patch, string field, T current)
    {
        if (!patch.TryGetMergePatchField(field, out JsonElement value))
            return current;
        try
        {
            return value.Deserialize<T>();
        }
        catch (JsonException)
        {
            throw new ValidationException($"'{field}' has an invalid value.");
        }
    }

    private static T? PatchEnum<T>(JsonElement patch, string field, T? current)
        where T : struct, Enum
    {
        if (!patch.TryGetMergePatchField(field, out JsonElement value))
            return current;
        return value.ValueKind == JsonValueKind.Null ? null : value.GetEnumName<T>(field);
    }

    private static NotificationChannelDetail ToDetail(NotificationChannelEntity channel) =>
        new(
            channel.Id,
            channel.Name,
            channel.Kind,
            channel.EventTypeNames,
            channel.TargetUrl,
            channel.AuthMode,
            channel.HmacSigningSecretEncrypted is not null,
            channel.PayloadTemplate,
            channel.PayloadContentType,
            channel.EmailRecipients,
            channel.EmailSubjectTemplate,
            channel.EmailBodyTemplate,
            channel.MaxDeliveryAttempts,
            channel.IsDisabled,
            channel.Comments,
            channel.CreatedAtUtc,
            channel.UpdatedAtUtc
        );

    private static NotificationDeliveryDetail ToDeliveryDetail(NotificationDeliveryEntity row) =>
        new(
            row.Id,
            row.ChannelId,
            row.ChannelName,
            row.ChannelKind,
            row.EventTypeName,
            row.Payload,
            row.Status,
            row.AttemptCount,
            row.MaxAttempts,
            row.LastAttemptedAtUtc,
            row.NextRetryDueUtc,
            row.LastHttpStatusCode,
            row.LastErrorMessage,
            row.CompletedAtUtc,
            row.CreatedAtUtc
        );
}
