using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Dns.Server.Notifications.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests;

/// <summary>
///     This class tests <see cref="NotificationDeliveryRetrySweepService" /> on a SQLite-backed
///     <see cref="WebhookTestHost" /> with a local Kestrel server as the webhook receiver. Each
///     test calls <see cref="NotificationDeliveryRetrySweepService.SweepAsync" /> once instead of
///     waiting for <see cref="NotificationDeliveryOptions.SweepInterval" />. It covers resuming a
///     due delivery to success or dead letter, three due rows resumed in parallel on one
///     context, the service loop surviving a failing sweep, and the retention query that removes old
///     completed rows.
/// </summary>
public sealed class NotificationDeliveryRetrySweepServiceTests : IAsyncLifetime
{
    private readonly WebhookTestHost _testHost = new();
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-dns-webhook-sweep-tests-{Guid.NewGuid()}.sqlite3"
    );
    private WebApplication _fakeServer;
    private int _failuresBeforeSuccess;
    private int _barrierArrivals;
    private int _barrierConcurrent;
    private int _barrierMaxConcurrent;
    private readonly TaskCompletionSource _barrierOpen = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    /// <summary>
    ///     Starts the retry fixture with a controllable HTTP sender and test repositories.
    /// </summary>
    public async Task InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _fakeServer = builder.Build();

        int requestCount = 0;
        _fakeServer.MapPost(
            "/webhook",
            (HttpContext context) =>
            {
                int requestNumber = Interlocked.Increment(ref requestCount);
                return requestNumber <= _failuresBeforeSuccess
                    ? Results.StatusCode(StatusCodes.Status500InternalServerError)
                    : Results.Ok();
            }
        );

        // Holds each response until three requests are in flight, which proves that the sweep
        // sends them in parallel. If they were sent one by one the third would never arrive, so
        // the wait times out and the test fails on its concurrency assertion.
        _fakeServer.MapPost(
            "/barrier",
            async () =>
            {
                int concurrent = Interlocked.Increment(ref _barrierConcurrent);
                int seen;
                do
                {
                    seen = Volatile.Read(ref _barrierMaxConcurrent);
                } while (
                    concurrent > seen
                    && Interlocked.CompareExchange(ref _barrierMaxConcurrent, concurrent, seen)
                        != seen
                );

                if (Interlocked.Increment(ref _barrierArrivals) >= 3)
                    _barrierOpen.TrySetResult();

                await Task.WhenAny(_barrierOpen.Task, Task.Delay(TimeSpan.FromSeconds(3)));
                Interlocked.Decrement(ref _barrierConcurrent);
                return Results.Ok();
            }
        );

        await _fakeServer.StartAsync();

        await _testHost.InitializeAsync(
            _databasePath,
            initialRetryDelay: TimeSpan.FromMilliseconds(1),
            maxRetryDelay: TimeSpan.FromMilliseconds(5),
            sweepInterval: TimeSpan.FromHours(1) // Unused: the tests call SweepAsync directly.
        );
    }

    /// <summary>Releases fixture services and their owned dependencies.</summary>
    public async Task DisposeAsync()
    {
        await _fakeServer.StopAsync();
        await _fakeServer.DisposeAsync();
        await _testHost.DisposeAsync();

        TemporaryFiles.DeleteSqliteDatabase(_databasePath);
    }

    private string TargetUrl => $"{_fakeServer.Urls.First()}/webhook";

    /// <summary>Checks that a successful retry marks the existing due row as delivered.</summary>
    [Fact]
    public async Task SweepAsync_ResumesADueDeliveryAndAdvancesItToSuccess()
    {
        // A sweep makes one attempt per due delivery, and the seeded first attempt made no
        // request (see SeedFirstAttemptAsync), so the one request this sweep sends must succeed.
        _failuresBeforeSuccess = 0;

        Guid attemptId = await SeedFirstAttemptAsync("resume-to-success", MaxDeliveryAttempts: 5);

        NotificationDeliveryRetrySweepService sweepService = GetSweepService();

        // The seeded attempt is already Pending with an elapsed NextRetryDueUtc (see
        // SeedFirstAttemptAsync), so this single sweep pass finds and resumes it.
        (int resumed, _) = await sweepService.SweepAsync();
        Assert.Equal(1, resumed);

        NotificationDeliveryEntity attempt = await GetAttemptAsync(attemptId);
        Assert.Equal(NotificationDeliveryStatusEnum.Succeeded, attempt.Status);
        Assert.Equal(2, attempt.AttemptCount);
    }

    /// <summary>
    ///     Checks that a failed retry at the attempt limit moves the due row to dead letter.
    /// </summary>
    [Fact]
    public async Task SweepAsync_ResumesADueDeliveryThroughToDeadLetter()
    {
        _failuresBeforeSuccess = int.MaxValue;

        Guid attemptId = await SeedFirstAttemptAsync(
            "resume-to-dead-letter",
            MaxDeliveryAttempts: 2
        );

        NotificationDeliveryRetrySweepService sweepService = GetSweepService();

        (int resumed, _) = await sweepService.SweepAsync();
        Assert.Equal(1, resumed);

        NotificationDeliveryEntity attempt = await GetAttemptAsync(attemptId);
        Assert.Equal(NotificationDeliveryStatusEnum.DeadLettered, attempt.Status);
        Assert.Equal(2, attempt.AttemptCount);
    }

    /// <summary>
    ///     Checks that retries for distinct subscriptions can overlap and that every result is saved.
    /// </summary>
    [Fact]
    public async Task SweepAsync_WithThreeDueRowsOfThreeSubscriptions_ResumesThemInParallelAndSavesAll()
    {
        List<Guid> attemptIds = [];
        for (int index = 0; index < 3; index++)
            attemptIds.Add(
                await SeedFirstAttemptAsync($"parallel-{index}", MaxDeliveryAttempts: 5, "/barrier")
            );

        (int resumed, _) = await GetSweepService().SweepAsync();

        Assert.Equal(3, resumed);
        Assert.Equal(3, _barrierMaxConcurrent);
        foreach (Guid attemptId in attemptIds)
        {
            NotificationDeliveryEntity attempt = await GetAttemptAsync(attemptId);
            Assert.Equal(NotificationDeliveryStatusEnum.Succeeded, attempt.Status);
            Assert.Equal(2, attempt.AttemptCount);
        }
    }

    /// <summary>
    ///     Checks that a failing sweep emits one warning and waits the configured interval before
    ///     trying again.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenEverySweepThrows_WaitsTheIntervalAndWarnsOncePerSweep()
    {
        ThrowingScopeFactory scopeFactory = new();
        CapturingLogger<NotificationDeliveryRetrySweepService> logger = new();
        NotificationDeliveryRetrySweepService service = new(
            scopeFactory,
            new StaticOptionsMonitor<NotificationDeliveryOptions>(
                new NotificationDeliveryOptions { SweepInterval = TimeSpan.FromMilliseconds(200) }
            ),
            logger
        );

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(1));
        await service.StopAsync(CancellationToken.None);

        Assert.InRange(scopeFactory.Calls, 3, 7);
        Assert.Equal(
            scopeFactory.Calls,
            logger.Entries.Count(entry => entry.Level == LogLevel.Warning)
        );
    }

    /// <summary>
    ///     Checks that a zero sweep interval warns once and falls back to the default delay.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WithAZeroSweepInterval_WaitsTheDefaultAndWarnsOnceAboutIt()
    {
        ThrowingScopeFactory scopeFactory = new();
        CapturingLogger<NotificationDeliveryRetrySweepService> logger = new();
        NotificationDeliveryRetrySweepService service = new(
            scopeFactory,
            new StaticOptionsMonitor<NotificationDeliveryOptions>(
                new NotificationDeliveryOptions { SweepInterval = TimeSpan.Zero }
            ),
            logger
        );

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(1));
        await service.StopAsync(CancellationToken.None);

        Assert.InRange(scopeFactory.Calls, 1, 2);
        Assert.Single(
            logger.Entries,
            entry => entry.Level == LogLevel.Warning && entry.Message.Contains("SweepInterval")
        );
    }

    /// <summary>
    ///     Checks that retention prunes expired terminal rows while keeping pending deliveries.
    /// </summary>
    [Fact]
    public async Task SweepAsync_RemovesTerminalDeliveriesPastTheRetentionPeriodButNeverAPendingOne()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await using (AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope())
        {
            INotificationDeliveryRepository repository =
                scope.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();
            IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            // An old Succeeded row, past a one-hour retention window.
            await repository.AddAsync(
                new NotificationDeliveryEntity
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = now.AddHours(-3),
                    ChannelId = Guid.NewGuid(),
                    ChannelName = "old-succeeded",
                    EventTypeName = "DnsZoneChanged",
                    Payload = "{}",
                    Status = NotificationDeliveryStatusEnum.Succeeded,
                    AttemptCount = 1,
                    MaxAttempts = 5,
                    LastAttemptedAtUtc = now.AddHours(-3),
                    CompletedAtUtc = now.AddHours(-3),
                }
            );

            // A recent DeadLettered row, inside the retention window, which must stay.
            await repository.AddAsync(
                new NotificationDeliveryEntity
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = now.AddMinutes(-5),
                    ChannelId = Guid.NewGuid(),
                    ChannelName = "recent-dead-lettered",
                    EventTypeName = "DnsZoneChanged",
                    Payload = "{}",
                    Status = NotificationDeliveryStatusEnum.DeadLettered,
                    AttemptCount = 3,
                    MaxAttempts = 3,
                    LastAttemptedAtUtc = now.AddMinutes(-5),
                    CompletedAtUtc = now.AddMinutes(-5),
                }
            );

            // An old Pending row, which must stay whatever its age, since it may still be retried.
            await repository.AddAsync(
                new NotificationDeliveryEntity
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = now.AddHours(-3),
                    ChannelId = Guid.NewGuid(),
                    ChannelName = "old-but-still-pending",
                    EventTypeName = "DnsZoneChanged",
                    Payload = "{}",
                    Status = NotificationDeliveryStatusEnum.Pending,
                    AttemptCount = 1,
                    MaxAttempts = 5,
                    LastAttemptedAtUtc = now.AddHours(-3),
                    NextRetryDueUtc = now.AddHours(100), // Far in the future, so never due.
                }
            );

            await unitOfWork.SaveChangesAsync();
        }

        // SweepAsync calls this repository method with a cutoff from AttemptRetentionPeriod.
        // The test calls it directly with a one-hour cutoff instead of building a host with that
        // retention period, as DnsQueryLogCleanupServiceTests does for the query log.
        await using AsyncServiceScope verifyScope = _testHost.Host.Services.CreateAsyncScope();
        INotificationDeliveryRepository verifyRepository =
            verifyScope.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();

        int removed = await verifyRepository.DeleteCompletedOlderThanAsync(now.AddHours(-1));
        Assert.Equal(1, removed);

        IReadOnlyList<NotificationDeliveryEntity> remaining = await verifyRepository.ListAsync();
        Assert.Equal(2, remaining.Count);
        Assert.Contains(remaining, item => item.ChannelName == "recent-dead-lettered");
        Assert.Contains(remaining, item => item.ChannelName == "old-but-still-pending");
    }

    /// <summary>
    ///     This test seeds a completed row older than the default 30-day retention period and a
    ///     recent one, runs one sweep and checks that the second value of the result counts the
    ///     one removed row. The values are read by name so a rename of the field breaks the build.
    /// </summary>
    [Fact]
    public async Task SweepAsync_WithCompletedRowsPastTheRetention_ReturnsHowManyItRemoved()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await using (AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope())
        {
            INotificationDeliveryRepository repository =
                scope.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();
            IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            foreach (
                (string name, DateTimeOffset completedAtUtc) in new[]
                {
                    ("past-retention", now.AddDays(-40)),
                    ("inside-retention", now.AddMinutes(-5)),
                }
            )
            {
                await repository.AddAsync(
                    new NotificationDeliveryEntity
                    {
                        Id = Guid.NewGuid(),
                        CreatedAtUtc = completedAtUtc,
                        ChannelId = Guid.NewGuid(),
                        ChannelName = name,
                        EventTypeName = "DnsZoneChanged",
                        Payload = "{}",
                        Status = NotificationDeliveryStatusEnum.Succeeded,
                        AttemptCount = 1,
                        MaxAttempts = 5,
                        LastAttemptedAtUtc = completedAtUtc,
                        CompletedAtUtc = completedAtUtc,
                    }
                );
            }

            await unitOfWork.SaveChangesAsync();
        }

        var result = await GetSweepService().SweepAsync();

        Assert.Equal(0, result.Resumed);
        Assert.Equal(1, result.Removed);
    }

    /// <summary>
    ///     This method saves a subscription and a delivery whose first attempt failed, without
    ///     calling <see cref="NotificationDeliveryService.DeliverAsync" /> or sending a request: the row
    ///     is <see cref="NotificationDeliveryStatusEnum.Pending" /> with a
    ///     <see cref="NotificationDeliveryEntity.NextRetryDueUtc" /> already passed, as a delivery
    ///     waiting across a restart would be. The next <see cref="NotificationDeliveryRetrySweepService.SweepAsync" />
    ///     picks it up without any waiting.
    /// </summary>
    private async Task<Guid> SeedFirstAttemptAsync(
        string subscriptionName,
        int MaxDeliveryAttempts,
        string path = "/webhook"
    )
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        INotificationChannelRepository subscriptionRepository =
            scope.ServiceProvider.GetRequiredService<INotificationChannelRepository>();
        INotificationDeliveryRepository attemptRepository =
            scope.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        NotificationChannelEntity subscription = new()
        {
            Id = Guid.NewGuid(),
            Name = subscriptionName,
            TargetUrl = $"{_fakeServer.Urls.First()}{path}",
            EventTypeNames = ["DnsZoneChanged"],
            MaxDeliveryAttempts = MaxDeliveryAttempts,
        };
        await subscriptionRepository.AddAsync(subscription);

        Guid attemptId = Guid.NewGuid();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        await attemptRepository.AddAsync(
            new NotificationDeliveryEntity
            {
                Id = attemptId,
                CreatedAtUtc = now,
                ChannelId = subscription.Id,
                ChannelName = subscription.Name,
                EventTypeName = "DnsZoneChanged",
                Payload = """{"eventType":"DnsZoneChanged","data":{}}""",
                Status = NotificationDeliveryStatusEnum.Pending,
                AttemptCount = 1,
                MaxAttempts = MaxDeliveryAttempts,
                LastAttemptedAtUtc = now,
                LastHttpStatusCode = 500,
                LastErrorMessage = "received non-success status 500",
                NextRetryDueUtc = now.AddMilliseconds(-1), // Already due.
            }
        );

        await unitOfWork.SaveChangesAsync();
        return attemptId;
    }

    private async Task<NotificationDeliveryEntity> GetAttemptAsync(Guid attemptId)
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        INotificationDeliveryRepository repository =
            scope.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();
        return await repository.GetByIdAsync(attemptId);
    }

    /// <summary>
    ///     This method gets the <see cref="NotificationDeliveryRetrySweepService" /> instance the host
    ///     registered with <c>AddHostedService&lt;T&gt;()</c>. That registration resolves only as
    ///     <see cref="IHostedService" />, so it is found among those, as
    ///     <c>ManagedServiceRegistry.Build</c> in <c>Ninlil.Web</c> does.
    /// </summary>
    private NotificationDeliveryRetrySweepService GetSweepService() =>
        _testHost
            .Host.Services.GetServices<IHostedService>()
            .OfType<NotificationDeliveryRetrySweepService>()
            .Single();

    /// <summary>
    ///     This class is an <see cref="IServiceScopeFactory" /> whose every scope request throws,
    ///     which makes each sweep fail before it reads anything, and counts the requests.
    /// </summary>
    private sealed class ThrowingScopeFactory : IServiceScopeFactory
    {
        private int _calls;

        /// <summary>The number of sweeps that tried to start.</summary>
        public int Calls => Volatile.Read(ref _calls);

        /// <inheritdoc />
        public IServiceScope CreateScope()
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("The sweep always fails.");
        }
    }
}
