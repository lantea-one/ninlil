using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Events.Broker;
using Ninlil.Dns.Server.Notifications.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests;

/// <summary>
///     Verifies placeholder matching, escaping, and validation on representative server events.
/// </summary>
public sealed class NotificationTemplateRendererTests
{
    /// <summary>JSON substitutions preserve quotes, line breaks, and literal placeholder text.</summary>
    [Fact]
    public void Render_InJsonStrings_EscapesValuesAndDoesNotExpandInsertedTokens()
    {
        const string zoneName = "one\"\\two\n{{eventType}}";
        DnsZoneChangedEvent domainEvent = new(DateTimeOffset.UnixEpoch, Guid.Empty, zoneName);
        string result = NotificationTemplateRenderer.Render(
            """{"zone":"{{event.zoneName}}","type":"{{eventType}}"}""",
            domainEvent,
            "DnsZoneChanged",
            NotificationTemplateEscapeMode.Json
        );

        using JsonDocument payload = JsonDocument.Parse(result);
        Assert.Equal(zoneName, payload.RootElement.GetProperty("zone").GetString());
        Assert.Equal("DnsZoneChanged", payload.RootElement.GetProperty("type").GetString());
    }

    /// <summary>Template markup remains intact while substituted values become HTML text.</summary>
    [Fact]
    public void Render_InHtml_EscapesTheValueWithoutChangingTemplateMarkup()
    {
        DnsZoneChangedEvent domainEvent = new(DateTimeOffset.UnixEpoch, Guid.Empty, "<zone>&");
        string result = NotificationTemplateRenderer.Render(
            "<p>{{event.zoneName}}</p>",
            domainEvent,
            "DnsZoneChanged",
            NotificationTemplateEscapeMode.Html
        );

        Assert.Equal("<p>&lt;zone&gt;&amp;</p>", result);
    }

    /// <summary>An object can open against a placeholder without consuming the object's braces.</summary>
    [Fact]
    public void Render_WithAdjacentBraces_PreservesTemplateBracesAndPlainText()
    {
        DnsZoneChangedEvent domainEvent = new(DateTimeOffset.UnixEpoch, Guid.Empty, "<zone>&");
        string result = NotificationTemplateRenderer.Render(
            "{{{event.zoneName}}}",
            domainEvent,
            "DnsZoneChanged",
            NotificationTemplateEscapeMode.None
        );

        Assert.Equal("{<zone>&}", result);
    }

    /// <summary>A template can use fields from different event types and common event metadata.</summary>
    [Fact]
    public void Render_WithFieldsFromAnotherEvent_LeavesTheMissingValuesEmpty()
    {
        DnsCacheEvictedEvent domainEvent = new(
            DateTimeOffset.UnixEpoch.AddHours(1).ToOffset(TimeSpan.FromHours(1)),
            "test",
            3
        );
        string result = NotificationTemplateRenderer.Render(
            "{{event.zoneName}}|{{event.entryCount}}|{{occurredAtUtc}}|{{server.hostName}}",
            domainEvent,
            "DnsCacheEvicted",
            NotificationTemplateEscapeMode.None
        );

        Assert.Equal($"|3|1970-01-01T01:00:00.0000000+00:00|{Environment.MachineName}", result);
    }

    /// <summary>Validation uses the union of deliverable events' camel-case JSON properties.</summary>
    [Theory]
    [InlineData(NotificationTemplateEscapeMode.Json)]
    [InlineData(NotificationTemplateEscapeMode.Html)]
    [InlineData(NotificationTemplateEscapeMode.None)]
    public void Validate_WithFieldsFromDifferentEvents_ReportsUnknownTokens(
        NotificationTemplateEscapeMode mode
    )
    {
        const string template = """
            {{eventType}} {{occurredAtUtc}} {{server.hostName}} {{event.zoneName}}
            {{event.reason}} {{event.entryCount}} {{event.signatureExpiresAtUtc}}
            {{event.domain}} {{event.expiresAtUtc}} {{event.errorMessage}}
            {{event.keyTag}} {{event.newState}} {{event.clientId}} {{event.displayName}}
            {{event.clientIdentifier}} {{event.address}} {{event.leaseId}} {{event.changeKind}}
            {{event.ipAddress}} {{event.hostName}} {{event.scopeName}} {{event.protocolVersion}}
            {{event.nope}} {{event.ZoneName}} {{event.nope}} {{event.reason + 1}}
            """;

        Assert.Equal(
            ["{{event.nope}}", "{{event.ZoneName}}", "{{event.reason + 1}}"],
            NotificationTemplateRenderer.Validate(template, mode)
        );
    }

    /// <summary>Each subscription can test a synthetic event through its configured sender.</summary>
    [Fact]
    public async Task SendTestAsync_ForEachCatalogEvent_RendersACorrespondingExample()
    {
        CapturingSender sender = new();
        FakeNotificationDeliveryRepository deliveries = new();
        FakeUnitOfWork unitOfWork = new();
        NotificationDeliveryService service = new(
            new FakeNotificationChannelRepository([]),
            deliveries,
            unitOfWork,
            [sender],
            new StaticOptionsMonitor<NotificationDeliveryOptions>(
                new NotificationDeliveryOptions()
            ),
            NullLogger<NotificationDeliveryService>.Instance
        );

        foreach (string eventTypeName in NotificationEventCatalog.EventTypeNames)
        {
            NotificationChannelEntity channel = new()
            {
                Kind = NotificationChannelKindEnum.Webhook,
                EventTypeNames = [eventTypeName],
                PayloadTemplate = "{{eventType}}|{{occurredAtUtc}}",
            };

            DeliveryAttemptOutcome outcome = await service.SendTestAsync(
                channel,
                CancellationToken.None
            );

            Assert.True(outcome.Success);
            Assert.True(
                DnsServerEventTypeRegistry.TryGetName(sender.Event.GetType(), out string name)
            );
            Assert.Equal(eventTypeName, name);
            Assert.StartsWith($"{eventTypeName}|", sender.Payload);
            Assert.NotEqual(DateTimeOffset.MinValue, sender.Event.OccurredAtUtc);
        }

        Assert.Equal(NotificationEventCatalog.EventTypeNames.Count, sender.AttemptCount);
        Assert.Empty(deliveries.Items);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    /// <summary>Captures synthetic events and rendered payloads without making network requests.</summary>
    private sealed class CapturingSender : INotificationChannelSender
    {
        /// <summary>Use the webhook path for synthetic event dispatch.</summary>
        public NotificationChannelKindEnum Kind => NotificationChannelKindEnum.Webhook;

        /// <summary>Most recent event supplied to the renderer.</summary>
        public IDnsServerEvent Event { get; private set; }

        /// <summary>Most recent rendered message supplied to the sender.</summary>
        public string Payload { get; private set; }

        /// <summary>Total calls to the sender.</summary>
        public int AttemptCount { get; private set; }

        /// <inheritdoc />
        public string Render(
            NotificationChannelEntity channel,
            IDnsServerEvent domainEvent,
            string eventTypeName
        )
        {
            Event = domainEvent;
            return NotificationTemplateRenderer.Render(
                channel.PayloadTemplate,
                domainEvent,
                eventTypeName,
                NotificationTemplateEscapeMode.None
            );
        }

        /// <inheritdoc />
        public Task<DeliveryAttemptOutcome> SendAsync(
            NotificationChannelEntity channel,
            string payload,
            CancellationToken stoppingToken
        )
        {
            Payload = payload;
            AttemptCount++;
            return Task.FromResult(new DeliveryAttemptOutcome(true, null, null));
        }
    }
}
