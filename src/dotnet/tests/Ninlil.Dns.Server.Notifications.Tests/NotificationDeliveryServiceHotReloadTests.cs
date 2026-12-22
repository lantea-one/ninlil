using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Notifications.Extension;
using Ninlil.Dns.Server.Notifications.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests;

/// <summary>
///     This class tests that a change to <see cref="NotificationDeliveryOptions.InitialRetryDelay" />
///     written with <see cref="Server.Presets.PresetConfigurationFileApplier" /> (as
///     <c>NotificationDeliverySettingsController.Patch</c> in <c>Ninlil.Web</c> does) changes the
///     backoff of the next attempt of an existing <see cref="NotificationDeliveryService" />, without
///     a restart. It uses a reload-on-change JSON configuration file, so the value flows through
///     <see cref="IOptionsMonitor{TOptions}" /> as in production, and a local Kestrel server
///     that always fails. The test reads the saved
///     <see cref="NotificationDeliveryEntity.NextRetryDueUtc" /> instead of timing a wait,
///     since only <see cref="NotificationDeliveryRetrySweepService" /> waits between attempts.
/// </summary>
public sealed class NotificationDeliveryServiceHotReloadTests : IAsyncLifetime
{
    private WebApplication _fakeServer;
    private int _requestCount;
    private int _failuresBeforeSuccess;

    /// <summary>
    ///     Starts the loopback webhook endpoint and lets the test control its failure count.
    /// </summary>
    public async Task InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _fakeServer = builder.Build();

        _fakeServer.MapPost(
            "/webhook",
            (HttpContext context) =>
            {
                int requestNumber = Interlocked.Increment(ref _requestCount);

                return requestNumber <= _failuresBeforeSuccess
                    ? Results.StatusCode(StatusCodes.Status500InternalServerError)
                    : Results.Ok();
            }
        );

        await _fakeServer.StartAsync();
    }

    /// <summary>Stops and disposes the loopback webhook endpoint.</summary>
    public async Task DisposeAsync()
    {
        await _fakeServer.StopAsync();
        await _fakeServer.DisposeAsync();
    }

    private string TargetUrl => $"{_fakeServer.Urls.First()}/webhook";

    /// <summary>The named client reads its timeout on creation even while a handler is pooled.</summary>
    [Fact]
    public async Task CreateClient_AfterTimeoutReload_UsesTheUpdatedTimeoutImmediately()
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection()
            .Build();
        string key = $"{NotificationDeliveryOptions.SectionName}:RequestTimeout";
        configuration[key] = "00:00:05";
        ServiceCollection services = new();
        services.AddNinlilDnsServerNotifications(configuration);
        await using ServiceProvider provider = services.BuildServiceProvider();
        IHttpClientFactory factory = provider.GetRequiredService<IHttpClientFactory>();
        using HttpClient first = factory.CreateClient(WebhookChannelSender.HttpClientName);

        configuration[key] = "00:00:17";
        configuration.Reload();
        using HttpClient next = factory.CreateClient(WebhookChannelSender.HttpClientName);

        Assert.Equal(TimeSpan.FromSeconds(5), first.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(17), next.Timeout);
    }

    /// <summary>
    ///     Checks that a preset file update changes the delay calculated on the next failure without
    ///     restarting the service.
    /// </summary>
    [Fact]
    public async Task AWriteThroughPresetConfigurationFileApplier_ChangesTheRetryDelayTheVeryNextAttemptComputes_WithNoRestart()
    {
        // A directory for this test rather than the shared temp directory: the file watcher
        // behind reloadOnChange reports every change in the directory it watches, and on a busy
        // machine unrelated churn there can overflow its queue and drop the change we wait for.
        string directory = Directory
            .CreateTempSubdirectory("ninlil-dns-webhook-initial-retry-delay-hot-reload-")
            .FullName;
        string path = Path.Combine(directory, "appsettings.json");

        try
        {
            // A reload-on-change JSON file provider, the same kind of source
            // WebApplication.CreateBuilder() sets up for appsettings.json.
            IConfigurationRoot configuration = new ConfigurationBuilder()
                .AddJsonFile(path, optional: true, reloadOnChange: true)
                .Build();

            ServiceCollection services = new();
            services.Configure<NotificationDeliveryOptions>(
                configuration.GetSection(NotificationDeliveryOptions.SectionName)
            );
            services.AddHttpClient(WebhookChannelSender.HttpClientName);
            await using ServiceProvider provider = services.BuildServiceProvider();

            IOptionsMonitor<NotificationDeliveryOptions> monitor = provider.GetRequiredService<
                IOptionsMonitor<NotificationDeliveryOptions>
            >();

            // Seed a short initial retry delay and a generous max/timeout.
            await Server.Presets.PresetConfigurationFileApplier.ApplyAsync(
                [
                    new Server.Presets.PresetConfigurationSetting(
                        NotificationDeliveryOptions.SectionName,
                        nameof(NotificationDeliveryOptions.InitialRetryDelay),
                        "00:00:00.010"
                    ),
                    new Server.Presets.PresetConfigurationSetting(
                        NotificationDeliveryOptions.SectionName,
                        nameof(NotificationDeliveryOptions.MaxRetryDelay),
                        "00:01:00"
                    ),
                    new Server.Presets.PresetConfigurationSetting(
                        NotificationDeliveryOptions.SectionName,
                        nameof(NotificationDeliveryOptions.RequestTimeout),
                        "00:00:05"
                    ),
                ],
                path
            );

            await WaitForReloadAsync(
                monitor,
                () => monitor.CurrentValue.InitialRetryDelay == TimeSpan.FromMilliseconds(10)
            );

            FakeNotificationDeliveryRepository attemptRepository = new();
            NotificationChannelEntity subscription = new()
            {
                Id = Guid.NewGuid(),
                Name = "hot-reload-subscription",
                TargetUrl = TargetUrl,
                EventTypeNames = ["DnsZoneChanged"],
                MaxDeliveryAttempts = 5,
            };

            NotificationDeliveryService deliveryService = new(
                new FakeNotificationChannelRepository([subscription]),
                attemptRepository,
                new FakeUnitOfWork(),
                [
                    new WebhookChannelSender(
                        new WebhookCredentialProtector(new EphemeralDataProtectionProvider()),
                        provider.GetRequiredService<IHttpClientFactory>()
                    ),
                ],
                monitor,
                NullLogger<NotificationDeliveryService>.Instance
            );

            // Every attempt fails; the test only looks at the computed backoff.
            _failuresBeforeSuccess = int.MaxValue;

            await deliveryService.DeliverAsync(
                new DnsZoneChangedEvent(DateTimeOffset.UtcNow, Guid.NewGuid(), "example.com"),
                CancellationToken.None
            );

            NotificationDeliveryEntity attempt = Assert.Single(attemptRepository.Items);
            Assert.Equal(1, attempt.AttemptCount);

            TimeSpan firstDelay =
                attempt.NextRetryDueUtc!.Value - attempt.LastAttemptedAtUtc!.Value;
            Assert.True(
                firstDelay < TimeSpan.FromMilliseconds(200),
                $"Expected the short 10ms InitialRetryDelay to drive the first computed backoff, got {firstDelay}."
            );

            // The same write NotificationDeliverySettingsController.Patch makes, raising the initial
            // retry delay a hundredfold.
            await Server.Presets.PresetConfigurationFileApplier.ApplyAsync(
                [
                    new Server.Presets.PresetConfigurationSetting(
                        NotificationDeliveryOptions.SectionName,
                        nameof(NotificationDeliveryOptions.InitialRetryDelay),
                        "00:00:01"
                    ),
                ],
                path
            );

            // Wait for the exact value because a late notification from the first write
            // can arrive during this wait.
            await WaitForReloadAsync(
                monitor,
                () => monitor.CurrentValue.InitialRetryDelay == TimeSpan.FromSeconds(1)
            );

            // The retry uses the delay from the configuration monitor at the time of the
            // attempt. The second attempt doubles InitialRetryDelay.
            await deliveryService.ResumeAttemptAsync(attempt, CancellationToken.None);

            Assert.Equal(2, attempt.AttemptCount);
            TimeSpan secondDelay =
                attempt.NextRetryDueUtc!.Value - attempt.LastAttemptedAtUtc!.Value;
            Assert.True(
                secondDelay >= TimeSpan.FromMilliseconds(1900)
                    && secondDelay <= TimeSpan.FromMilliseconds(2500),
                $"Expected the new 1s InitialRetryDelay to drive a ~2s second backoff, got {secondDelay}."
            );
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup; a leftover temporary directory is harmless.
            }
        }
    }

    /// <summary>
    ///     This method polls until <paramref name="condition" /> holds, for up to ten seconds,
    ///     because the JSON configuration provider reloads a changed file only after a short
    ///     debounce delay.
    /// </summary>
    private static async Task WaitForReloadAsync(
        IOptionsMonitor<NotificationDeliveryOptions> monitor,
        Func<bool> condition
    )
    {
        CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        while (!condition() && !cts.IsCancellationRequested)
            await Task.Delay(50);

        Assert.True(condition(), "The configuration reload did not happen within the timeout.");
    }
}
