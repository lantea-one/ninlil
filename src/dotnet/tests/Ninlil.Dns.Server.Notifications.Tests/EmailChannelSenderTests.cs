using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Identity.Email;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Notifications.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests;

/// <summary>
///     Exercises email notifications through the delivery engine with an in-memory history and a
///     recording sender, so rendering, per-recipient delivery and retry behavior need no relay.
/// </summary>
public sealed class EmailChannelSenderTests
{
    /// <summary>Every recipient receives its own message for a matching event.</summary>
    [Fact]
    public async Task Deliver_ForAnEmailChannel_SendsOneMailPerRecipient()
    {
        RecordingEmailSender emailSender = new();
        NotificationChannelEntity channel = CreateChannel();
        FakeNotificationDeliveryRepository history = new();
        NotificationDeliveryService delivery = CreateService(channel, history, emailSender);

        await delivery.DeliverAsync(ZoneChanged(), CancellationToken.None);

        Assert.Equal(
            channel.EmailRecipients,
            emailSender.Messages.Select(message => message.Recipient)
        );
        Assert.All(
            emailSender.Messages,
            message =>
            {
                Assert.Equal("Zone modified", message.Subject);
                Assert.Equal("A DNS zone changed.", message.Body);
            }
        );
        NotificationDeliveryEntity attempt = Assert.Single(history.Items);
        Assert.Equal(NotificationDeliveryStatusEnum.Succeeded, attempt.Status);
        Assert.Equal(NotificationChannelKindEnum.Email, attempt.ChannelKind);
        Assert.Null(attempt.LastHttpStatusCode);

        using JsonDocument payload = JsonDocument.Parse(attempt.Payload);
        Assert.Equal("Zone modified", payload.RootElement.GetProperty("subject").GetString());
        Assert.Equal("A DNS zone changed.", payload.RootElement.GetProperty("body").GetString());
    }

    /// <summary>Event values are safe in HTML and cannot add a new subject header.</summary>
    [Fact]
    public void Render_WithMarkupAndLineBreaks_EscapesOnlyBodyValuesAndRemovesSubjectLineBreaks()
    {
        NotificationChannelEntity channel = CreateChannel();
        channel.EmailSubjectTemplate = "Zone {{event.zoneName}}\nupdated";
        channel.EmailBodyTemplate = "<strong>{{event.zoneName}}</strong>";
        EmailChannelSender sender = CreateSender(new RecordingEmailSender());

        string rendered = sender.Render(
            channel,
            ZoneChanged("<zone>&\r\n.example"),
            "DnsZoneChanged"
        );

        using JsonDocument payload = JsonDocument.Parse(rendered);
        Assert.Equal(
            "Zone <zone>&.exampleupdated",
            payload.RootElement.GetProperty("subject").GetString()
        );
        string body = payload.RootElement.GetProperty("body").GetString();
        Assert.StartsWith("<strong>&lt;zone&gt;&amp;", body);
        Assert.EndsWith(".example</strong>", body);
    }

    /// <summary>A partial failure retries every recipient once with the stored message.</summary>
    [Fact]
    public async Task Deliver_WithRecipientFailure_RetriesAllRecipientsOnceUsingStoredPayload()
    {
        const string sensitiveSmtpReply = "SMTP response containing synthetic credential";
        RecordingEmailSender emailSender = new()
        {
            Callback = (address, _) =>
                address == "first@example.invalid"
                    ? Task.FromException(new InvalidOperationException(sensitiveSmtpReply))
                    : Task.CompletedTask,
        };
        NotificationChannelEntity channel = CreateChannel();
        channel.MaxDeliveryAttempts = 10;
        FakeNotificationDeliveryRepository history = new();
        NotificationDeliveryService delivery = CreateService(channel, history, emailSender);

        await delivery.DeliverAsync(ZoneChanged(), CancellationToken.None);

        NotificationDeliveryEntity attempt = Assert.Single(history.Items);
        Assert.Equal(NotificationDeliveryStatusEnum.Pending, attempt.Status);
        Assert.Equal(1, attempt.AttemptCount);
        Assert.Equal(2, attempt.MaxAttempts);
        Assert.NotNull(attempt.NextRetryDueUtc);
        Assert.False(string.IsNullOrWhiteSpace(attempt.LastErrorMessage));
        Assert.DoesNotContain(sensitiveSmtpReply, attempt.LastErrorMessage);
        Assert.Equal(
            channel.EmailRecipients,
            emailSender.Messages.Select(message => message.Recipient)
        );
        string originalPayload = attempt.Payload;
        channel.EmailSubjectTemplate = "New subject";
        channel.EmailBodyTemplate = "New body";

        await delivery.ResumeDueAsync([attempt], CancellationToken.None);

        Assert.Same(attempt, Assert.Single(history.Items));
        Assert.Equal(NotificationDeliveryStatusEnum.DeadLettered, attempt.Status);
        Assert.Equal(2, attempt.AttemptCount);
        Assert.Null(attempt.NextRetryDueUtc);
        Assert.NotNull(attempt.CompletedAtUtc);
        Assert.DoesNotContain(sensitiveSmtpReply, attempt.LastErrorMessage);
        Assert.Equal(originalPayload, attempt.Payload);
        Assert.Equal(
            channel.EmailRecipients.Concat(channel.EmailRecipients),
            emailSender.Messages.Select(message => message.Recipient)
        );
        Assert.All(
            emailSender.Messages,
            message =>
            {
                Assert.Equal("Zone modified", message.Subject);
                Assert.Equal("A DNS zone changed.", message.Body);
            }
        );
    }

    /// <summary>A restored row with an excessive limit cannot trigger a third email send.</summary>
    [Fact]
    public async Task ResumeDueAsync_AfterTwoEmailAttempts_StopsWithoutContactingSmtp()
    {
        RecordingEmailSender emailSender = new();
        NotificationChannelEntity channel = CreateChannel();
        FakeNotificationDeliveryRepository history = new();
        NotificationDeliveryService delivery = CreateService(channel, history, emailSender);
        NotificationDeliveryEntity attempt = new()
        {
            Id = Guid.NewGuid(),
            ChannelId = channel.Id,
            ChannelKind = channel.Kind,
            Payload = CreateSender(emailSender).Render(channel, ZoneChanged(), "DnsZoneChanged"),
            AttemptCount = 2,
            MaxAttempts = 10,
            NextRetryDueUtc = DateTimeOffset.UtcNow,
        };
        await history.AddAsync(attempt, CancellationToken.None);

        Assert.Equal(0, await delivery.ResumeDueAsync([attempt], CancellationToken.None));

        Assert.Empty(emailSender.Messages);
        Assert.Equal(NotificationDeliveryStatusEnum.DeadLettered, attempt.Status);
        Assert.Equal(2, attempt.MaxAttempts);
        Assert.Equal(2, attempt.AttemptCount);
        Assert.Null(attempt.NextRetryDueUtc);
    }

    /// <summary>There is no retry when the SMTP host is absent.</summary>
    [Fact]
    public async Task Deliver_WithoutAnSmtpHost_DeadLettersWithoutTryingAnyRecipient()
    {
        RecordingEmailSender emailSender = new();
        NotificationChannelEntity channel = CreateChannel();
        FakeNotificationDeliveryRepository history = new();
        NotificationDeliveryService delivery = CreateService(
            channel,
            history,
            emailSender,
            smtpHost: null
        );

        await delivery.DeliverAsync(ZoneChanged(), CancellationToken.None);

        Assert.Empty(emailSender.Messages);
        NotificationDeliveryEntity attempt = Assert.Single(history.Items);
        Assert.Equal(NotificationDeliveryStatusEnum.DeadLettered, attempt.Status);
        Assert.Equal(1, attempt.AttemptCount);
        Assert.Null(attempt.NextRetryDueUtc);
        Assert.Equal("SMTP is not configured", attempt.LastErrorMessage);
    }

    /// <summary>A host shutdown interrupts the send and prevents subsequent recipient calls.</summary>
    [Fact]
    public async Task Send_WhenStopped_PropagatesCancellationWithoutTryingMoreRecipients()
    {
        using CancellationTokenSource stop = new();
        RecordingEmailSender emailSender = new()
        {
            Callback = (_, token) =>
            {
                stop.Cancel();
                return Task.FromCanceled(token);
            },
        };
        NotificationChannelEntity channel = CreateChannel();
        EmailChannelSender sender = CreateSender(emailSender);
        string payload = sender.Render(channel, ZoneChanged(), "DnsZoneChanged");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.SendAsync(channel, payload, stop.Token)
        );

        Assert.Equal(channel.EmailRecipients[0], Assert.Single(emailSender.Messages).Recipient);
    }

    private static NotificationChannelEntity CreateChannel() =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = "Email operator",
            Kind = NotificationChannelKindEnum.Email,
            EventTypeNames = ["DnsZoneChanged"],
            EmailRecipients = ["first@example.invalid", "second@example.invalid"],
            EmailSubjectTemplate = "Zone modified",
            EmailBodyTemplate = "A DNS zone changed.",
        };

    private static DnsZoneChangedEvent ZoneChanged(string name = "example.invalid") =>
        new(DateTimeOffset.UtcNow, Guid.NewGuid(), name);

    private static EmailChannelSender CreateSender(
        RecordingEmailSender emailSender,
        string smtpHost = "smtp.example.invalid"
    ) =>
        new(
            emailSender,
            new StaticOptionsMonitor<EmailSenderOptions>(new() { SmtpHost = smtpHost })
        );

    private static NotificationDeliveryService CreateService(
        NotificationChannelEntity channel,
        FakeNotificationDeliveryRepository history,
        RecordingEmailSender emailSender,
        string smtpHost = "smtp.example.invalid"
    ) =>
        new(
            new FakeNotificationChannelRepository([channel]),
            history,
            new FakeUnitOfWork(),
            [CreateSender(emailSender, smtpHost)],
            new StaticOptionsMonitor<NotificationDeliveryOptions>(
                new NotificationDeliveryOptions()
            ),
            NullLogger<NotificationDeliveryService>.Instance
        );

    /// <summary>Records the arguments to each send without connecting to a mail relay.</summary>
    private sealed class RecordingEmailSender : IEmailSender
    {
        /// <summary>The recorded messages in send order, including calls that fail.</summary>
        public List<(string Recipient, string Subject, string Body)> Messages { get; } = [];

        /// <summary>Controls which sends fail or cancel.</summary>
        public Func<string, CancellationToken, Task> Callback { get; init; }

        /// <inheritdoc />
        public Task SendAsync(
            string toAddress,
            string subject,
            string htmlBody,
            CancellationToken stoppingToken = default
        )
        {
            Messages.Add((toAddress, subject, htmlBody));
            return Callback?.Invoke(toAddress, stoppingToken) ?? Task.CompletedTask;
        }
    }
}
