using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     This class covers <c>GET /status</c> over HTTP on the shared in-process host. A caller
///     without a token sees only the overall status; a caller with <c>status:read</c> (here the
///     bootstrap administrator, whose wildcard grants it) also gets one entry per health check,
///     and all registered checks must be present. A dead-lettered notification delivery saved
///     through the repository must turn the <c>notificationDelivery</c> check Degraded.
/// </summary>
[Collection(WebTestCollection.Name)]
public class StatusEndpointTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>
    ///     This constant contains every health-check name <c>Program.cs</c> registers; each must
    ///     appear in an authenticated response.
    /// </summary>
    private static readonly string[] ExpectedCheckNames =
    [
        "storage",
        "tlsCertificate",
        "forwarders",
        "eventBroker",
        "valkey",
        "dnssec",
        "transports",
        "diskSpace",
        "cluster",
        "notificationDelivery",
        "dhcpServices",
    ];

    private async Task<HttpClient> CreateAuthenticatedClientAsync()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage loginResponse = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(
                NinlilDnsWebApplicationFactory.AdminUserName,
                NinlilDnsWebApplicationFactory.AdminPassword
            )
        );
        loginResponse.EnsureSuccessStatusCode();

        LoginResponse login = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );

        return client;
    }

    /// <summary>Keeps service component details out of the anonymous status response.</summary>
    [Fact]
    public async Task Status_WithoutAToken_ReturnsHighLevelStatusOnly()
    {
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/status");

        // A Degraded or Unhealthy check still gives a 200: the endpoint reports status and is
        // not an availability gate.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        StatusResponse status = await response.Content.ReadFromJsonAsync<StatusResponse>();
        Assert.False(string.IsNullOrWhiteSpace(status.Status));
        Assert.Null(status.Components);
    }

    /// <summary>
    ///     Returns a component breakdown when the caller's token grants status access.
    /// </summary>
    [Fact]
    public async Task Status_WithAnAuthenticatedStatusReadToken_ReturnsFullComponentBreakdown()
    {
        HttpClient client = await CreateAuthenticatedClientAsync();

        HttpResponseMessage response = await client.GetAsync("/status");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        StatusResponse status = await response.Content.ReadFromJsonAsync<StatusResponse>();
        Assert.False(string.IsNullOrWhiteSpace(status.Status));
        Assert.NotNull(status.Components);
        Assert.DoesNotContain(status.Components, component => component.Name == "webhookDelivery");

        foreach (string expectedName in ExpectedCheckNames)
            Assert.Contains(status.Components, component => component.Name == expectedName);

        // Every component must have a status and a description, not just a name.
        foreach (StatusComponent component in status.Components)
        {
            Assert.False(string.IsNullOrWhiteSpace(component.Status));
            Assert.False(string.IsNullOrWhiteSpace(component.Description));
        }
    }

    /// <summary>
    ///     Marks notification delivery degraded after recent dead-letter attempts across channel
    ///     kinds.
    /// </summary>
    [Fact]
    public async Task Status_WithRecentDeadLetters_ReportsAllChannelKindsAsDegraded()
    {
        string webhookName = $"status-check-webhook-{Guid.NewGuid():N}";
        string emailName = $"status-check-email-{Guid.NewGuid():N}";

        // The same check covers failed deliveries from every channel kind.
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            INotificationDeliveryRepository attemptRepository =
                scope.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();
            IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            foreach (
                (NotificationChannelKindEnum kind, string name) in new[]
                {
                    (NotificationChannelKindEnum.Webhook, webhookName),
                    (NotificationChannelKindEnum.Email, emailName),
                }
            )
            {
                await attemptRepository.AddAsync(
                    new NotificationDeliveryEntity
                    {
                        Id = Guid.NewGuid(),
                        CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1),
                        ChannelId = Guid.NewGuid(),
                        ChannelName = name,
                        ChannelKind = kind,
                        EventTypeName = "DnsZoneChanged",
                        Payload = "{}",
                        Status = NotificationDeliveryStatusEnum.DeadLettered,
                        AttemptCount = 2,
                        MaxAttempts = 2,
                        LastAttemptedAtUtc = DateTimeOffset.UtcNow,
                        LastErrorMessage = "Endpoint unavailable",
                        CompletedAtUtc = DateTimeOffset.UtcNow,
                    }
                );
            }
            await unitOfWork.SaveChangesAsync();
        }

        HttpClient client = await CreateAuthenticatedClientAsync();
        HttpResponseMessage response = await client.GetAsync("/status");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        StatusResponse status = await response.Content.ReadFromJsonAsync<StatusResponse>();
        StatusComponent notificationDeliveryComponent = Assert.Single(
            status.Components,
            component => component.Name == "notificationDelivery"
        );
        Assert.Equal("Degraded", notificationDeliveryComponent.Status);
        Assert.Contains(webhookName, notificationDeliveryComponent.Description);
        Assert.Contains(emailName, notificationDeliveryComponent.Description);
    }
}
