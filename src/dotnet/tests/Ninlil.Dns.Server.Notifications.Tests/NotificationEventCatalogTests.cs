using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Core.Events.Broker;
using Ninlil.Dns.Server.Notifications.Extension;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests;

/// <summary>
///     This class tests <see cref="NotificationEventCatalog" /> against a plain
///     <see cref="ServiceCollection" /> that <c>AddNinlilDnsServerNotifications</c> filled, so the
///     catalog and the subscriber registrations cannot drift apart, and against the event type
///     registry, so every catalog name resolves.
/// </summary>
public sealed class NotificationEventCatalogTests
{
    /// <summary>Discovery is available to both kinds of channel.</summary>
    [Fact]
    public void IsDeliverable_ForClientDiscovered_ReturnsTrue() =>
        Assert.True(NotificationEventCatalog.IsDeliverable("ClientDiscovered"));

    /// <summary>
    ///     Checks that notification registration subscribes exactly once to every catalog event type.
    /// </summary>
    [Fact]
    public void AddNinlilDnsServerNotifications_RegistersOneSubscriberForEachCatalogTypeAndNoOther()
    {
        ServiceCollection services = new();
        services.AddNinlilDnsServerNotifications(new ConfigurationBuilder().Build());

        List<Type> registeredEventTypes =
        [
            .. services
                .Where(descriptor =>
                    descriptor.ServiceType.IsGenericType
                    && descriptor.ServiceType.GetGenericTypeDefinition()
                        == typeof(IDnsServerEventSubscriber<>)
                )
                .Select(descriptor =>
                {
                    Type eventType = descriptor.ServiceType.GetGenericArguments()[0];
                    Assert.Equal(
                        typeof(NotificationDeliverySubscriber<>).MakeGenericType(eventType),
                        descriptor.ImplementationType
                    );
                    return eventType;
                }),
        ];

        Assert.Equal(
            NotificationEventCatalog.EventTypes.OrderBy(type => type.Name),
            registeredEventTypes.OrderBy(type => type.Name)
        );
        Assert.Equal(12, registeredEventTypes.Count);
    }

    /// <summary>
    ///     Checks that the event names used by notifications come from the shared registry.
    /// </summary>
    [Fact]
    public void EventTypeNames_AreTheRegistryNamesOfTheCatalogTypes()
    {
        foreach (Type type in NotificationEventCatalog.EventTypes)
        {
            Assert.True(DnsServerEventTypeRegistry.TryGetName(type, out string name));
            Assert.Contains(name, NotificationEventCatalog.EventTypeNames);
            Assert.True(NotificationEventCatalog.IsDeliverable(name));
        }

        Assert.Equal(
            NotificationEventCatalog.EventTypes.Count,
            NotificationEventCatalog.EventTypeNames.Count
        );
    }

    /// <summary>Rejects an event name absent from the notification catalog.</summary>
    [Theory]
    [InlineData("DnsQueryReceived")]
    [InlineData("DnsQueryAnswered")]
    [InlineData("UserAccountChanged")]
    [InlineData("NotARealEventType")]
    [InlineData("dnszonechanged")]
    [InlineData("")]
    [InlineData(null)]
    public void IsDeliverable_ForANameOutsideTheCatalog_IsFalse(string name)
    {
        Assert.False(NotificationEventCatalog.IsDeliverable(name));
    }
}
