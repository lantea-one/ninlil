using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Notifications.Tests;

/// <summary>
///     This class tests <see cref="NotificationDeliveryService.DeliverAsync" /> and the retry sweep on
///     a SQLite-backed <see cref="WebhookTestHost" />: one real EF Core context per scope, so two
///     operations that overlap on it would fail like they do in production. A local Kestrel
///     server is the receiver and counts the requests it gets. It covers several matching
///     subscriptions for one event, and a subscription whose credential or signing secret was
///     encrypted with another key ring (an <see cref="EphemeralDataProtectionProvider" /> that
///     is not the host's), which must dead-letter without sending a request.
/// </summary>
public sealed class WebhookDeliverySqliteTests : IAsyncLifetime
{
    private const string UnreadableMessage = "cannot be decrypted";

    private readonly WebhookTestHost _testHost = new();
    private readonly string _databasePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-dns-webhook-sqlite-tests-{Guid.NewGuid()}.sqlite3"
    );

    /// <summary>
    ///     This protector encrypts with a key ring the host does not have, so the host's
    ///     <see cref="WebhookCredentialProtector" /> cannot decrypt what it wrote.
    /// </summary>
    private readonly WebhookCredentialProtector _foreignProtector = new(
        new EphemeralDataProtectionProvider()
    );
    private WebApplication _fakeServer;
    private int _requestCount;

    /// <summary>
    ///     Starts a SQLite fixture to exercise persistence through the delivery service.
    /// </summary>
    public async Task InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _fakeServer = builder.Build();
        _fakeServer.MapPost(
            "/webhook",
            () =>
            {
                Interlocked.Increment(ref _requestCount);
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

    /// <summary>Disposes fixture services and their SQLite resources.</summary>
    public async Task DisposeAsync()
    {
        await _fakeServer.StopAsync();
        await _fakeServer.DisposeAsync();
        await _testHost.DisposeAsync();

        TemporaryFiles.DeleteSqliteDatabase(_databasePath);
    }

    private string TargetUrl => $"{_fakeServer.Urls.First()}/webhook";

    /// <summary>Checks that two matching subscriptions persist distinct attempt rows.</summary>
    [Fact]
    public async Task DeliverAsync_WithTwoMatchingSubscriptions_SavesTwoAttemptRows()
    {
        Guid zoneId = Guid.NewGuid();
        Guid first = await SeedSubscriptionAsync("two-a");
        Guid second = await SeedSubscriptionAsync("two-b");

        await DeliverAsync(zoneId);

        IReadOnlyList<NotificationDeliveryEntity> rows = await ListAttemptsAsync();
        Assert.Contains(rows, row => row.ChannelId == first);
        Assert.Contains(rows, row => row.ChannelId == second);
        Assert.All(rows, row => Assert.Equal(NotificationDeliveryStatusEnum.Succeeded, row.Status));
        Assert.Equal(2, rows.Count);
        Assert.Equal(2, _requestCount);
    }

    /// <summary>
    ///     Checks that an unreadable credential persists a dead-lettered row before any request is
    ///     sent.
    /// </summary>
    [Fact]
    public async Task DeliverAsync_WithAnUnreadableCredential_SavesADeadLetteredRowAndSendsNothing()
    {
        Guid id = await SeedSubscriptionAsync(
            "unreadable-credential",
            authCredentialsEncrypted: _foreignProtector.ProtectAuthCredentials(
                """{"BearerToken":"x"}"""
            ),
            authMode: WebhookAuthModeEnum.Bearer
        );

        await DeliverAsync(Guid.NewGuid());

        NotificationDeliveryEntity row = Assert.Single(await ListAttemptsAsync());
        Assert.Equal(id, row.ChannelId);
        Assert.Equal(NotificationDeliveryStatusEnum.DeadLettered, row.Status);
        Assert.Contains(UnreadableMessage, row.LastErrorMessage);
        Assert.Null(row.NextRetryDueUtc);
        Assert.Equal(0, _requestCount);
    }

    /// <summary>
    ///     Checks that an unreadable signing secret persists a dead-lettered row without sending an
    ///     unsigned request.
    /// </summary>
    [Fact]
    public async Task DeliverAsync_WithAnUnreadableSigningSecret_SavesADeadLetteredRowAndSendsNothing()
    {
        await SeedSubscriptionAsync(
            "unreadable-secret",
            hmacSigningSecretEncrypted: _foreignProtector.ProtectHmacSigningSecret("secret")
        );

        await DeliverAsync(Guid.NewGuid());

        NotificationDeliveryEntity row = Assert.Single(await ListAttemptsAsync());
        Assert.Equal(NotificationDeliveryStatusEnum.DeadLettered, row.Status);
        Assert.Contains(UnreadableMessage, row.LastErrorMessage);
        Assert.Equal(0, _requestCount);
    }

    /// <summary>
    ///     Checks that a retry with an unreadable credential is dead-lettered and absent from the next
    ///     sweep.
    /// </summary>
    [Fact]
    public async Task SweepAsync_ForAPendingRowWithAnUnreadableCredential_DeadLettersItOnceAndFindsNothingNext()
    {
        Guid channelId = await SeedSubscriptionAsync(
            "pending-unreadable",
            authCredentialsEncrypted: _foreignProtector.ProtectAuthCredentials(
                """{"BearerToken":"x"}"""
            ),
            authMode: WebhookAuthModeEnum.Bearer
        );
        Guid attemptId = await SeedDueRowAsync(channelId);

        NotificationDeliveryRetrySweepService sweep = GetSweepService();
        (int first, _) = await sweep.SweepAsync();
        (int second, _) = await sweep.SweepAsync();

        Assert.Equal(1, first);
        Assert.Equal(0, second);
        NotificationDeliveryEntity row = await GetAttemptAsync(attemptId);
        Assert.Equal(NotificationDeliveryStatusEnum.DeadLettered, row.Status);
        Assert.Contains(UnreadableMessage, row.LastErrorMessage);
        Assert.Equal(0, _requestCount);
    }

    /// <summary>
    ///     Checks that a retry with an unreadable signing secret is dead-lettered and absent from the
    ///     next sweep.
    /// </summary>
    [Fact]
    public async Task SweepAsync_ForAPendingRowWithAnUnreadableSigningSecret_DeadLettersItOnceAndFindsNothingNext()
    {
        Guid channelId = await SeedSubscriptionAsync(
            "pending-unreadable-secret",
            hmacSigningSecretEncrypted: _foreignProtector.ProtectHmacSigningSecret("secret")
        );
        Guid attemptId = await SeedDueRowAsync(channelId);

        NotificationDeliveryRetrySweepService sweep = GetSweepService();
        (int first, _) = await sweep.SweepAsync();
        (int second, _) = await sweep.SweepAsync();

        Assert.Equal(1, first);
        Assert.Equal(0, second);
        Assert.Equal(
            NotificationDeliveryStatusEnum.DeadLettered,
            (await GetAttemptAsync(attemptId)).Status
        );
        Assert.Equal(0, _requestCount);
    }

    private async Task DeliverAsync(Guid zoneId)
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        NotificationDeliveryService service =
            scope.ServiceProvider.GetRequiredService<NotificationDeliveryService>();
        await service.DeliverAsync(
            new DnsZoneChangedEvent(DateTimeOffset.UtcNow, zoneId, "example.com"),
            CancellationToken.None
        );
    }

    private async Task<Guid> SeedSubscriptionAsync(
        string name,
        string authCredentialsEncrypted = null,
        WebhookAuthModeEnum authMode = WebhookAuthModeEnum.None,
        string hmacSigningSecretEncrypted = null
    )
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        INotificationChannelRepository repository =
            scope.ServiceProvider.GetRequiredService<INotificationChannelRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        NotificationChannelEntity subscription = new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            TargetUrl = TargetUrl,
            EventTypeNames = ["DnsZoneChanged"],
            MaxDeliveryAttempts = 5,
            AuthMode = authMode,
            AuthCredentialsEncrypted = authCredentialsEncrypted,
            HmacSigningSecretEncrypted = hmacSigningSecretEncrypted,
        };
        await repository.AddAsync(subscription);
        await unitOfWork.SaveChangesAsync();
        return subscription.Id;
    }

    private async Task<Guid> SeedDueRowAsync(Guid channelId)
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        INotificationDeliveryRepository repository =
            scope.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid attemptId = Guid.NewGuid();
        await repository.AddAsync(
            new NotificationDeliveryEntity
            {
                Id = attemptId,
                CreatedAtUtc = now,
                ChannelId = channelId,
                ChannelName = "seeded",
                EventTypeName = "DnsZoneChanged",
                Payload = """{"eventType":"DnsZoneChanged","data":{}}""",
                Status = NotificationDeliveryStatusEnum.Pending,
                AttemptCount = 1,
                MaxAttempts = 5,
                LastAttemptedAtUtc = now,
                NextRetryDueUtc = now.AddMilliseconds(-1),
            }
        );
        await unitOfWork.SaveChangesAsync();
        return attemptId;
    }

    private async Task<IReadOnlyList<NotificationDeliveryEntity>> ListAttemptsAsync()
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<INotificationDeliveryRepository>()
            .ListAsync();
    }

    private async Task<NotificationDeliveryEntity> GetAttemptAsync(Guid attemptId)
    {
        await using AsyncServiceScope scope = _testHost.Host.Services.CreateAsyncScope();
        return await scope
            .ServiceProvider.GetRequiredService<INotificationDeliveryRepository>()
            .GetByIdAsync(attemptId);
    }

    private NotificationDeliveryRetrySweepService GetSweepService() =>
        _testHost
            .Host.Services.GetServices<IHostedService>()
            .OfType<NotificationDeliveryRetrySweepService>()
            .Single();
}
