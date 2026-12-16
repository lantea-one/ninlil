using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Ninlil.Common.Valkey.Extension;

// Define our namespace.
namespace Ninlil.Common.Valkey.Tests;

/// <summary>
///     Starts the optional Valkey service with invalid client options. Validation can fail
///     while parsing or later when the client checks its command map, before any network I/O.
/// </summary>
public sealed class ValkeyConfigurationTests
{
    /// <summary>
    ///     A configuration error must leave the host running with a degraded health check.
    ///     Neither the error nor the connection string belongs in the status response.
    /// </summary>
    [Theory]
    [InlineData("invalidOption=secret-marker")]
    [InlineData("$ECHO=,$PING=,$TIME=,$EXISTS=")]
    public async Task Connect_WithInvalidOptions_DegradesHealthWithoutStoppingHost(string options)
    {
        using IHost host = new HostBuilder()
            .ConfigureAppConfiguration(configuration =>
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string>
                    {
                        ["Valkey:ConnectionString"] = $"localhost,password=secret-marker,{options}",
                    }
                )
            )
            .ConfigureServices((context, services) => services.AddValkey(context.Configuration))
            .Build();

        await host.StartAsync();
        BackgroundService service = Assert.IsAssignableFrom<BackgroundService>(
            host.Services.GetRequiredService<IValkeyConnection>()
        );
        await service.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(
            host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested
        );
        HealthReport report = await host
            .Services.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync();
        HealthReportEntry entry = report.Entries["valkey"];
        Assert.Equal(HealthStatus.Degraded, entry.Status);
        Assert.DoesNotContain("secret-marker", entry.Description);
        Assert.Null(entry.Exception);
        Assert.Empty(entry.Data);
    }
}
