using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Server.Notifications;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises the notification delivery settings upgrade through separate hosts and temporary
///     runtime configuration files.
/// </summary>
public partial class RuntimeConfigurationFileSourceTests
{
    /// <summary>Verifies that startup migrates the runtime file and binds its values immediately.</summary>
    [Fact]
    public async Task NotificationDelivery_OnStartup_MovesSavedSettingsAndKeepsCurrentValues()
    {
        using TempSettingsFile file = new();
        await File.WriteAllTextAsync(
            file.Path,
            """
            {
                "dnsserver": {
                    "webhooks": {
                        "delivery": {
                            "requesttimeout": "00:00:20",
                            "MaxRetryDelay": "00:03:00"
                        },
                        "Unrelated": "retain this setting"
                    },
                    "notifications": {
                        "delivery": {
                            "maxretrydelay": "00:04:00"
                        }
                    }
                },
                "Unrelated": { "Keep": true }
            }
            """
        );
        using EnvironmentScope scope = new((FilePathVariable, file.Path));

        using (StartupLogCapture log = new())
        using (WebApplicationFactory<Program> host = StartWithNotificationLogging(log))
        {
            NotificationDeliveryOptions options = host
                .Services.GetRequiredService<IOptionsMonitor<NotificationDeliveryOptions>>()
                .CurrentValue;
            Assert.Equal(TimeSpan.FromSeconds(20), options.RequestTimeout);
            Assert.Equal(TimeSpan.FromMinutes(4), options.MaxRetryDelay);

            string message = Assert
                .Single(
                    log.Messages,
                    item =>
                        item.Level == LogLevel.Information
                        && item.Message.Contains(
                            "Moved DnsServer:Webhooks:Delivery",
                            StringComparison.Ordinal
                        )
                )
                .Message;
            Assert.Contains("DnsServer:Notifications:Delivery", message);
        }

        string migrated = await File.ReadAllTextAsync(file.Path);
        using JsonDocument document = JsonDocument.Parse(migrated);
        JsonElement root = document.RootElement;
        JsonElement dns = root.GetProperty("DnsServer");
        JsonElement delivery = dns.GetProperty("Notifications").GetProperty("Delivery");
        Assert.Equal("00:00:20", delivery.GetProperty("RequestTimeout").GetString());
        Assert.Equal("00:04:00", delivery.GetProperty("MaxRetryDelay").GetString());
        Assert.False(dns.GetProperty("webhooks").TryGetProperty("delivery", out _));
        Assert.Equal(
            "retain this setting",
            dns.GetProperty("webhooks").GetProperty("Unrelated").GetString()
        );
        Assert.True(root.GetProperty("Unrelated").GetProperty("Keep").GetBoolean());

        using StartupLogCapture restartLog = new();
        using WebApplicationFactory<Program> restart = StartWithNotificationLogging(restartLog);
        Assert.Equal(migrated, await File.ReadAllTextAsync(file.Path));
        Assert.DoesNotContain(
            restartLog.Messages,
            item =>
                item.Message.Contains("Moved DnsServer:Webhooks:Delivery", StringComparison.Ordinal)
        );
    }

    /// <summary>
    ///     Checks that retired operator keys receive one specific warning and never configure delivery.
    /// </summary>
    [Fact]
    public async Task NotificationDelivery_WithRetiredConfiguration_LogsOneWarningAndIgnoresValues()
    {
        const string oldVariable = "NINLIL_DNS_SERVER_WEBHOOKS_DELIVERY_REQUEST_TIMEOUT";
        const string newVariable = "NINLIL_DNS_SERVER_NOTIFICATIONS_DELIVERY_REQUEST_TIMEOUT";
        const string oldFileKey = "DnsServer:Webhooks:Delivery:MaxRetryDelay";
        const string newFileKey = "DnsServer:Notifications:Delivery:MaxRetryDelay";
        using TempSettingsFile file = new();
        using TempSettingsFile operatorFile = new();
        const string operatorSettings =
            """{"DnsServer":{"Webhooks":{"Delivery":{"MaxRetryDelay":"00:42:53"}}}}""";
        await File.WriteAllTextAsync(file.Path, "{}");
        await File.WriteAllTextAsync(operatorFile.Path, operatorSettings);
        using EnvironmentScope scope = new(
            (FilePathVariable, file.Path),
            (oldVariable, "00:54:32")
        );
        using StartupLogCapture log = new();
        using WebApplicationFactory<Program> host = factory.CreateSecondHost(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddProvider(log));
            builder.ConfigureAppConfiguration(
                (_, configuration) => configuration.AddJsonFile(operatorFile.Path, optional: false)
            );
        });

        NotificationDeliveryOptions options = host
            .Services.GetRequiredService<IOptionsMonitor<NotificationDeliveryOptions>>()
            .CurrentValue;
        Assert.Equal(new NotificationDeliveryOptions().RequestTimeout, options.RequestTimeout);
        Assert.Equal(new NotificationDeliveryOptions().MaxRetryDelay, options.MaxRetryDelay);
        Assert.Equal("{}", await File.ReadAllTextAsync(file.Path));
        Assert.Equal(operatorSettings, await File.ReadAllTextAsync(operatorFile.Path));

        string warning = Assert
            .Single(
                log.Messages,
                item =>
                    item.Level == LogLevel.Warning
                    && item.Message.Contains(oldVariable, StringComparison.Ordinal)
            )
            .Message;
        Assert.Contains(newVariable, warning);
        Assert.Contains(oldFileKey, warning);
        Assert.Contains(newFileKey, warning);
        Assert.DoesNotContain("00:54:32", warning);
        Assert.DoesNotContain("00:42:53", warning);
    }

    private WebApplicationFactory<Program> StartWithNotificationLogging(StartupLogCapture log) =>
        factory.CreateSecondHost(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(log))
        );

    /// <summary>Records host log messages for assertions about startup diagnostics.</summary>
    private sealed class StartupLogCapture : ILoggerProvider
    {
        /// <summary>The entries recorded by loggers created for the host.</summary>
        public ConcurrentQueue<(LogLevel Level, string Message)> Messages { get; } = new();

        /// <inheritdoc />
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

        /// <inheritdoc />
        public void Dispose() { }

        /// <summary>Appends each formatted log entry to its provider's queue.</summary>
        private sealed class CapturingLogger(
            ConcurrentQueue<(LogLevel Level, string Message)> messages
        ) : ILogger
        {
            /// <inheritdoc />
            public IDisposable BeginScope<TState>(TState state)
                where TState : notnull => null;

            /// <inheritdoc />
            public bool IsEnabled(LogLevel logLevel) => true;

            /// <inheritdoc />
            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception exception,
                Func<TState, Exception, string> formatter
            ) => messages.Enqueue((logLevel, formatter(state, exception)));
        }
    }
}
