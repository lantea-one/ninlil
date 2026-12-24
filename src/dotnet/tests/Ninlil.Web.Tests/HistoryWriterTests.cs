using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Web.History;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Runs a separate history writer against the shared host's storage. Its first scope
///     fails, then real scopes persist later actions without replaying the lost batch.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class HistoryWriterTests(NinlilDnsWebApplicationFactory factory)
{
    /// <summary>The next successful batch uses fresh storage after an outage.</summary>
    [Fact]
    public async Task ExecuteAsync_StorageUnavailable_ContinuesWithNextBatch()
    {
        HistoryBuffer buffer = new();
        Guid lost = Guid.NewGuid();
        Guid saved = Guid.NewGuid();
        DateTimeOffset from = DateTimeOffset.UtcNow;
        FailOnceScopes scopes = new(factory.Services.GetRequiredService<IServiceScopeFactory>());
        using HistoryWriter writer = new(
            buffer,
            scopes,
            factory.Services.GetRequiredService<IHostApplicationLifetime>(),
            NullLogger<HistoryWriter>.Instance
        );
        buffer.Audit("Roles.Update", Guid.NewGuid(), lost, "PUT", 204);
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        await writer.StartAsync(timeout.Token);
        try
        {
            await scopes.Failed.Task.WaitAsync(timeout.Token);
            buffer.Audit("Roles.Update", Guid.NewGuid(), saved, "PUT", 204);
            while (true)
            {
                await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
                ILogRepository logs = scope.ServiceProvider.GetRequiredService<ILogRepository>();
                var rows = await logs.SearchAsync(
                    from,
                    DateTimeOffset.UtcNow,
                    LogSeverityEnum.Trace,
                    HistoryBuffer.AuditCategory,
                    0,
                    100,
                    timeout.Token
                );
                Assert.DoesNotContain(
                    rows,
                    row => row.PropertiesJson?.Contains(lost.ToString()) == true
                );
                if (rows.Any(row => row.PropertiesJson?.Contains(saved.ToString()) == true))
                    break;
                await Task.Delay(100, timeout.Token);
            }
        }
        finally
        {
            await writer.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>Fails only the first writer scope, leaving the shared host unchanged.</summary>
    private sealed class FailOnceScopes(IServiceScopeFactory scopes) : IServiceScopeFactory
    {
        /// <summary>Signals that the writer has taken its first batch out of the queue.</summary>
        public TaskCompletionSource Failed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc />
        public IServiceScope CreateScope() =>
            Failed.TrySetResult()
                ? throw new InvalidOperationException("Simulated storage outage.")
                : scopes.CreateScope();
    }
}
