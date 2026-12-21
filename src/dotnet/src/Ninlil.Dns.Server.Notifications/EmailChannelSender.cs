using System.Text.Json;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Identity.Email;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     Renders an email notification for the delivery history and sends it through the same SMTP
///     configuration as identity mail. Each recipient receives a separate message.
/// </summary>
/// <param name="emailSender">Sends each rendered message.</param>
/// <param name="options">Supplies the current SMTP host so disabled SMTP fails permanently.</param>
public sealed class EmailChannelSender(
    IEmailSender emailSender,
    IOptionsMonitor<EmailSenderOptions> options
) : INotificationChannelSender
{
    /// <inheritdoc />
    public NotificationChannelKindEnum Kind => NotificationChannelKindEnum.Email;

    /// <inheritdoc />
    public string Render(
        NotificationChannelEntity channel,
        IDnsServerEvent domainEvent,
        string eventTypeName
    )
    {
        string subject = NotificationTemplateRenderer.Render(
            channel.EmailSubjectTemplate ?? string.Empty,
            domainEvent,
            eventTypeName,
            NotificationTemplateEscapeMode.None
        );
        string body = NotificationTemplateRenderer.Render(
            channel.EmailBodyTemplate ?? string.Empty,
            domainEvent,
            eventTypeName,
            NotificationTemplateEscapeMode.Html
        );

        // Substituted event data can contain line breaks. A subject occupies one header line.
        subject = subject.Replace("\r", string.Empty).Replace("\n", string.Empty);
        return JsonSerializer.Serialize(new EmailPayload(subject, body), JsonSerializerOptions.Web);
    }

    /// <inheritdoc />
    public async Task<DeliveryAttemptOutcome> SendAsync(
        NotificationChannelEntity channel,
        string payload,
        CancellationToken stoppingToken
    )
    {
        stoppingToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(options.CurrentValue.SmtpHost))
            return new DeliveryAttemptOutcome(
                false,
                null,
                "SMTP is not configured",
                IsPermanent: true
            );

        EmailPayload message = null;
        if (payload is not null)
        {
            try
            {
                message = JsonSerializer.Deserialize<EmailPayload>(
                    payload,
                    JsonSerializerOptions.Web
                );
            }
            catch (JsonException)
            {
                // A stored malformed payload cannot be fixed by sending it again.
            }
        }

        if (
            string.IsNullOrWhiteSpace(message?.Subject)
            || string.IsNullOrWhiteSpace(message.Body)
            || message.Subject.Contains('\r')
            || message.Subject.Contains('\n')
        )
            return new DeliveryAttemptOutcome(
                false,
                null,
                "The stored email payload is invalid.",
                IsPermanent: true
            );

        if (channel.EmailRecipients is not { Count: > 0 })
            return new DeliveryAttemptOutcome(
                false,
                null,
                "The email channel has no recipients.",
                IsPermanent: true
            );

        bool failed = false;
        foreach (string recipient in channel.EmailRecipients)
        {
            stoppingToken.ThrowIfCancellationRequested();
            try
            {
                await emailSender.SendAsync(
                    recipient,
                    message.Subject,
                    message.Body,
                    stoppingToken
                );
            }
            catch (Exception) when (!stoppingToken.IsCancellationRequested)
            {
                // Try the rest of the recipients. SMTP failures may contain account details or
                // server replies, so keep the stored error independent of exception text.
                failed = true;
            }
        }

        stoppingToken.ThrowIfCancellationRequested();
        return failed
            ? new DeliveryAttemptOutcome(
                false,
                null,
                "SMTP delivery failed for one or more recipients."
            )
            : new DeliveryAttemptOutcome(true, null, null);
    }

    /// <summary>
    ///     Captures the rendered subject and body once so retries reuse the saved content.
    /// </summary>
    /// <param name="Subject">The subject with header line breaks removed.</param>
    /// <param name="Body">The HTML body with substituted values escaped.</param>
    private sealed record EmailPayload(string Subject, string Body);
}
