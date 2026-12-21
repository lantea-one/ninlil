using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Extension;

/// <summary>
///     This class provides our <see cref="IServiceCollection" /> extension for wiring up
///     Ninlil's outbound notifications: <see cref="WebhookCredentialProtector" />, the delivery engine
///     (<see cref="NotificationDeliveryService" /> and the webhook sender’s named <see cref="HttpClient" />),
///     <see cref="NotificationDeliveryRetrySweepService" /> (retries, dead-lettering and retention),
///     and <see cref="NotificationDeliverySubscriber{TEvent}" /> for each notification event type.
/// </summary>
public static class ServiceCollectionNotificationsExtension
{
    /// <summary>
    ///     This method registers <see cref="WebhookCredentialProtector" />, the outbound delivery
    ///     engine, the retry sweep hosted service, and an
    ///     <see cref="IDnsServerEventSubscriber{TEvent}" /> for each notification event type. The
    ///     composition root must also register
    ///     <see cref="Ninlil.Dns.Data.Abstractions.Repository.INotificationChannelRepository" />,
    ///     <see cref="Ninlil.Dns.Data.Abstractions.Repository.INotificationDeliveryRepository" />,
    ///     <see cref="Ninlil.Dns.Data.Abstractions.Repository.IUnitOfWork" /> and
    ///     <see cref="Ninlil.Dns.Identity.Email.IEmailSender" />.
    /// </summary>
    /// <param name="instance">The current <see cref="IServiceCollection" /> instance.</param>
    /// <param name="configuration">The configuration <see cref="NotificationDeliveryOptions" /> binds from.</param>
    /// <returns>The modified <paramref name="instance" /> of <see cref="IServiceCollection" />.</returns>
    public static IServiceCollection AddNinlilDnsServerNotifications(
        this IServiceCollection instance,
        IConfiguration configuration
    )
    {
        // Data Protection encrypts the subscription credentials and signing secret at rest.
        // AddDataProtection is safe to call more than once; Ninlil.Web's Program.cs also calls
        // it.
        instance.AddDataProtection();

        instance.AddSingleton<WebhookCredentialProtector>();

        instance.Configure<NotificationDeliveryOptions>(
            configuration.GetSection(NotificationDeliveryOptions.SectionName)
        );

        // One named HttpClient for every webhook attempt. IHttpClientFactory runs this callback
        // for each client it creates, and it reads the timeout through IOptionsMonitor rather
        // than IOptions (whose Value is cached for the process lifetime), so a changed
        // RequestTimeout applies to the next attempt.
        instance
            .AddHttpClient(WebhookChannelSender.HttpClientName)
            .ConfigureHttpClient(
                (provider, client) =>
                {
                    NotificationDeliveryOptions deliveryOptions = provider
                        .GetRequiredService<IOptionsMonitor<NotificationDeliveryOptions>>()
                        .CurrentValue;
                    client.Timeout = deliveryOptions.RequestTimeout;
                }
            );

        instance.AddScoped<INotificationChannelSender, WebhookChannelSender>();
        instance.AddScoped<INotificationChannelSender, EmailChannelSender>();
        instance.AddScoped<NotificationDeliveryService>();

        // Makes every retry; see NotificationDeliveryRetrySweepService.
        instance.AddHostedService<NotificationDeliveryRetrySweepService>();

        // One NotificationDeliverySubscriber<TEvent> per notification event type. DnsServerEventDispatcher
        // resolves subscribers for an event's exact runtime type, so the generic class closed
        // over each type is enough. These registrations must match
        // NotificationEventCatalog.EventTypes, which decides what a subscription may name.
        instance.AddSingleton<
            IDnsServerEventSubscriber<DnsZoneChangedEvent>,
            NotificationDeliverySubscriber<DnsZoneChangedEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<DnsCacheEvictedEvent>,
            NotificationDeliverySubscriber<DnsCacheEvictedEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<DnssecZoneResigningCompletedEvent>,
            NotificationDeliverySubscriber<DnssecZoneResigningCompletedEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<AcmeCertificateRenewalSucceededEvent>,
            NotificationDeliverySubscriber<AcmeCertificateRenewalSucceededEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<AcmeCertificateRenewalFailedEvent>,
            NotificationDeliverySubscriber<AcmeCertificateRenewalFailedEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<CloudDnsZoneSyncFailedEvent>,
            NotificationDeliverySubscriber<CloudDnsZoneSyncFailedEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<TrustAnchorRolloverEvent>,
            NotificationDeliverySubscriber<TrustAnchorRolloverEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<ClientDiscoveredEvent>,
            NotificationDeliverySubscriber<ClientDiscoveredEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<ClientWentOfflineEvent>,
            NotificationDeliverySubscriber<ClientWentOfflineEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<ClientCameOnlineEvent>,
            NotificationDeliverySubscriber<ClientCameOnlineEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<ClientAddressChangedEvent>,
            NotificationDeliverySubscriber<ClientAddressChangedEvent>
        >();
        instance.AddSingleton<
            IDnsServerEventSubscriber<DhcpLeaseChangedEvent>,
            NotificationDeliverySubscriber<DhcpLeaseChangedEvent>
        >();

        // We're done, return the IServiceCollection instance.
        return instance;
    }
}
