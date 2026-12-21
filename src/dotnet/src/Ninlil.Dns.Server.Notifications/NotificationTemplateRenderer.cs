using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications;

/// <summary>
///     Expands named placeholders in notification templates using the event and the server name.
///     Channel senders select the escaping mode for their destination.
/// </summary>
public static partial class NotificationTemplateRenderer
{
    private static readonly HashSet<string> KnownPlaceholders = new(
        NotificationEventCatalog
            .EventTypes.SelectMany(type => JsonSerializerOptions.Web.GetTypeInfo(type).Properties)
            .Select(property => $"event.{property.Name}")
            .Concat(["eventType", "occurredAtUtc", "server.hostName"]),
        StringComparer.Ordinal
    );

    /// <summary>
    ///     Expands placeholders once and escapes only the substitutions. A known event field
    ///     missing from this event expands to an empty string. Unknown placeholders remain intact.
    /// </summary>
    public static string Render(
        string template,
        IDnsServerEvent domainEvent,
        string eventTypeName,
        NotificationTemplateEscapeMode mode
    )
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(domainEvent);
        CheckMode(mode);

        JsonElement fields = JsonSerializer.SerializeToElement(
            domainEvent,
            domainEvent.GetType(),
            JsonSerializerOptions.Web
        );

        return PlaceholderPattern()
            .Replace(
                template,
                match =>
                {
                    string name = match.Groups[1].Value.Trim();
                    if (!KnownPlaceholders.Contains(name))
                        return match.Value;

                    string value = name switch
                    {
                        "eventType" => eventTypeName,
                        "occurredAtUtc" => domainEvent
                            .OccurredAtUtc.ToUniversalTime()
                            .ToString("O", CultureInfo.InvariantCulture),
                        "server.hostName" => Environment.MachineName,
                        _ => ReadField(fields, name["event.".Length..]),
                    };

                    return Escape(value ?? string.Empty, mode);
                }
            );
    }

    /// <summary>
    ///     Returns the distinct unknown placeholder tokens in order of first appearance.
    ///     The placeholder vocabulary is the same in all escaping modes.
    /// </summary>
    public static IReadOnlyList<string> Validate(
        string template,
        NotificationTemplateEscapeMode mode
    )
    {
        ArgumentNullException.ThrowIfNull(template);
        CheckMode(mode);

        return
        [
            .. PlaceholderPattern()
                .Matches(template)
                .Where(match => !KnownPlaceholders.Contains(match.Groups[1].Value.Trim()))
                .Select(match => match.Value)
                .Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    ///     Creates the example event for a test delivery without reading live DNS data.
    /// </summary>
    internal static IDnsServerEvent CreateTestEvent(string eventTypeName)
    {
        const string exampleName = "example.test";
        const string exampleIdentifier = "02:00:00:00:00:01";
        const string exampleAddress = "192.0.2.12";
        DateTimeOffset now = DateTimeOffset.UtcNow;

        return eventTypeName switch
        {
            "DnsZoneChanged" => new DnsZoneChangedEvent(now, Guid.Empty, exampleName),
            "DnsCacheEvicted" => new DnsCacheEvictedEvent(now, "test-delivery", 1),
            "DnssecZoneResigningCompleted" => new DnssecZoneResigningCompletedEvent(
                now,
                Guid.Empty,
                exampleName,
                now.AddDays(1)
            ),
            "AcmeCertificateRenewalSucceeded" => new AcmeCertificateRenewalSucceededEvent(
                now,
                exampleName,
                now.AddDays(30)
            ),
            "AcmeCertificateRenewalFailed" => new AcmeCertificateRenewalFailedEvent(
                now,
                exampleName,
                "Example certificate renewal failure"
            ),
            "CloudDnsZoneSyncFailed" => new CloudDnsZoneSyncFailedEvent(
                now,
                Guid.Empty,
                exampleName,
                "Example zone sync failure"
            ),
            "TrustAnchorRollover" => new TrustAnchorRolloverEvent(now, 12345, "Valid"),
            "ClientDiscovered" => new ClientDiscoveredEvent(
                now,
                Guid.Empty,
                exampleName,
                exampleIdentifier,
                exampleAddress
            ),
            "ClientWentOffline" => new ClientWentOfflineEvent(
                now,
                Guid.Empty,
                exampleName,
                exampleIdentifier,
                exampleAddress
            ),
            "ClientCameOnline" => new ClientCameOnlineEvent(
                now,
                Guid.Empty,
                exampleName,
                exampleIdentifier,
                exampleAddress
            ),
            "ClientAddressChanged" => new ClientAddressChangedEvent(
                now,
                Guid.Empty,
                exampleName,
                exampleIdentifier,
                exampleAddress
            ),
            "DhcpLeaseChanged" => new DhcpLeaseChangedEvent(
                now,
                Guid.Empty,
                DhcpLeaseChangeKindEnum.Granted
            )
            {
                IpAddress = exampleAddress,
                ClientIdentifier = exampleIdentifier,
                HostName = exampleName,
                ScopeName = "Example scope",
                ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            },
            _ => throw new ArgumentOutOfRangeException(nameof(eventTypeName)),
        };
    }

    private static void CheckMode(NotificationTemplateEscapeMode mode)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode));
    }

    private static string ReadField(JsonElement fields, string propertyName)
    {
        if (!fields.TryGetProperty(propertyName, out JsonElement value))
            return string.Empty;

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null => string.Empty,
            _ => value.GetRawText(),
        };
    }

    private static string Escape(string value, NotificationTemplateEscapeMode mode) =>
        mode switch
        {
            NotificationTemplateEscapeMode.Json => JsonEncodedText.Encode(value).ToString(),
            NotificationTemplateEscapeMode.Html => HtmlEncoder.Default.Encode(value),
            _ => value,
        };

    // Delimiters cannot contain braces, so adjacent object braces stay part of the template.
    [GeneratedRegex(@"\{\{([^{}]*)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();
}
