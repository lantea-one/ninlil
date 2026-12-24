using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dhcp.Server.Core.Tests;

/// <summary>
///     This test class covers <see cref="Dhcpv4LeaseExpirySweepService" />, which marks expired
///     active leases and publishes their events, by calling <c>SweepAsync</c> directly on a
///     <see cref="Dhcpv4EngineTestHost" /> with a temporary SQLite file. The loop tests start the
///     service itself over a scope factory whose lease repository always fails, and the race test
///     wraps the real repository so a renewal commits right after the sweep has listed the row.
/// </summary>
public sealed class Dhcpv4LeaseExpirySweepServiceTests : IAsyncLifetime
{
    private Dhcpv4EngineTestHost _host;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _host = new Dhcpv4EngineTestHost();
        await _host.InitializeAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await _host.DisposeAsync();

    /// <summary>
    ///     Sweeping an overdue row expires it and publishes its lease details for downstream
    ///     cleanup.
    /// </summary>
    [Fact]
    public async Task SweepAsync_ExpiresAnOverdueActiveLease_AndPublishesExpired()
    {
        DhcpScopeEntity scope = await _host.SeedScopeAsync(
            "sweep-scope",
            "192.0.2.140",
            "192.0.2.140"
        );
        LeaseEntity lease = await SeedActiveLeaseAsync(
            scope,
            "05:05:05:05:05:05",
            "192.0.2.140",
            DateTimeOffset.UtcNow.AddMinutes(-1)
        );

        Dhcpv4LeaseExpirySweepService sweepService = GetSweepService();

        int expiredCount = await sweepService.SweepAsync();

        Assert.Equal(1, expiredCount);

        LeaseEntity reloaded = await _host.FindLeaseAsync(scope.Name, "05:05:05:05:05:05");
        Assert.Equal(LeaseStateEnum.Expired, reloaded.State);

        DhcpLeaseChangedEvent published = Assert.IsType<DhcpLeaseChangedEvent>(
            Assert.Single(_host.PublishedEvents)
        );
        Assert.Equal(DhcpLeaseChangeKindEnum.Expired, published.ChangeKind);
        Assert.Equal(lease.Id, published.LeaseId);
        Assert.Equal(lease.IpAddress, published.IpAddress);
        Assert.Equal(lease.ClientIdentifier, published.ClientIdentifier);
        Assert.Equal(lease.ScopeName, published.ScopeName);
        Assert.Equal(lease.HostName, published.HostName);
        Assert.Equal(lease.ProtocolVersion, published.ProtocolVersion);
    }

    /// <summary>
    ///     The expiry pass leaves a future lease active and emits no notification for it.
    /// </summary>
    [Fact]
    public async Task SweepAsync_LeavesAnActiveLeaseNotYetOverdueAlone()
    {
        DhcpScopeEntity scope = await _host.SeedScopeAsync(
            "sweep-scope-2",
            "192.0.2.141",
            "192.0.2.141"
        );
        await SeedActiveLeaseAsync(
            scope,
            "06:06:06:06:06:06",
            "192.0.2.141",
            DateTimeOffset.UtcNow.AddHours(1)
        );

        Dhcpv4LeaseExpirySweepService sweepService = GetSweepService();

        int expiredCount = await sweepService.SweepAsync();

        Assert.Equal(0, expiredCount);
        Assert.Empty(_host.PublishedEvents);

        LeaseEntity reloaded = await _host.FindLeaseAsync(scope.Name, "06:06:06:06:06:06");
        Assert.Equal(LeaseStateEnum.Active, reloaded.State);
    }

    /// <summary>
    ///     Repeated sweep failures respect the configured delay and emit one warning for each
    ///     attempt.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenEverySweepFails_WaitsTheIntervalAndLogsOneWarningPerAttempt()
    {
        int attempts = 0;
        CountingLoggerProvider loggerProvider = new();
        TaskCompletionSource firstAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ServiceProvider provider = BuildFailingProvider(() =>
        {
            Interlocked.Increment(ref attempts);
            firstAttempt.TrySetResult();
        });
        using Dhcpv4LeaseExpirySweepService service = new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor(TimeSpan.FromMilliseconds(200)),
            loggerProvider.CreateLogger<Dhcpv4LeaseExpirySweepService>()
        );

        await service.StartAsync(CancellationToken.None);
        try
        {
            // BackgroundService schedules startup on the thread pool. Start measuring
            // the retry interval only after the first sweep reaches storage.
            await firstAttempt.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Assert.InRange(attempts, 1, 7);
        Assert.Equal(attempts, loggerProvider.Warnings);
    }

    /// <summary>
    ///     A zero interval triggers one fallback warning and allows only the initial failed
    ///     attempt within the observation period.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WithANonPositiveInterval_StillWaitsAndWarnsAboutItOnce()
    {
        int attempts = 0;
        CountingLoggerProvider loggerProvider = new();
        TaskCompletionSource firstAttempt = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using ServiceProvider provider = BuildFailingProvider(() =>
        {
            Interlocked.Increment(ref attempts);
            firstAttempt.TrySetResult();
        });
        using Dhcpv4LeaseExpirySweepService service = new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new StaticOptionsMonitor(TimeSpan.Zero),
            loggerProvider.CreateLogger<Dhcpv4LeaseExpirySweepService>()
        );

        await service.StartAsync(CancellationToken.None);
        try
        {
            // BackgroundService schedules startup on the thread pool. Start measuring
            // the retry interval only after the first sweep reaches storage.
            await firstAttempt.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        // The fallback interval is one minute, so only the startup sweep ran: one failure
        // warning plus the single fallback warning.
        Assert.Equal(1, attempts);
        Assert.Equal(2, loggerProvider.Warnings);
    }

    /// <summary>
    ///     A renewal committed between listing and writing prevents expiry and preserves the
    ///     renewed deadline.
    /// </summary>
    [Fact]
    public async Task SweepAsync_ALeaseRenewedAfterTheListing_StaysActiveAndPublishesNothing()
    {
        DhcpScopeEntity scope = await _host.SeedScopeAsync(
            "sweep-scope-race",
            "192.0.2.142",
            "192.0.2.142"
        );
        await SeedActiveLeaseAsync(
            scope,
            "07:07:07:07:07:07",
            "192.0.2.142",
            DateTimeOffset.UtcNow.AddMinutes(-1)
        );
        DateTimeOffset renewedExpiry = DateTimeOffset.UtcNow.AddHours(1);

        Dhcpv4LeaseExpirySweepService service = new(
            new InterceptingScopeFactory(
                _host.Host.Services.GetRequiredService<IServiceScopeFactory>(),
                async method =>
                {
                    // The renewal commits through its own scope between the sweep's load and write.
                    if (method.Name == nameof(ILeaseRepository.ListAsync))
                        await RenewAsync(scope, "07:07:07:07:07:07", renewedExpiry);
                }
            ),
            new StaticOptionsMonitor(TimeSpan.FromMinutes(1)),
            new CountingLoggerProvider().CreateLogger<Dhcpv4LeaseExpirySweepService>()
        );

        int expiredCount = await service.SweepAsync();

        Assert.Equal(0, expiredCount);
        Assert.Empty(_host.PublishedEvents);

        LeaseEntity reloaded = await _host.FindLeaseAsync(scope.Name, "07:07:07:07:07:07");
        Assert.Equal(LeaseStateEnum.Active, reloaded.State);
        Assert.True(reloaded.LeaseExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(30));
    }

    private async Task RenewAsync(
        DhcpScopeEntity scopeEntity,
        string clientIdentifier,
        DateTimeOffset expiresAtUtc
    )
    {
        await using AsyncServiceScope scope = _host.Host.Services.CreateAsyncScope();
        ILeaseRepository repository = scope.ServiceProvider.GetRequiredService<ILeaseRepository>();
        LeaseEntity lease = await repository.FindByClientIdentifierAsync(
            scopeEntity.Id,
            clientIdentifier
        );
        lease.LeaseExpiresAtUtc = expiresAtUtc;
        repository.Update(lease);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>
    ///     This method builds a provider whose lease repository throws on every call, counting
    ///     the calls through <paramref name="onCall" />.
    /// </summary>
    private static ServiceProvider BuildFailingProvider(Action onCall)
    {
        ServiceCollection services = new();
        services.AddScoped(_ =>
        {
            ILeaseRepository proxy = DispatchProxy.Create<ILeaseRepository, DelegateProxy>();
            ((DelegateProxy)(object)proxy).Handler = (_, _) =>
            {
                onCall();
                throw new InvalidOperationException("The database is unavailable.");
            };
            return proxy;
        });
        services.AddSingleton<IDnsServerEventPublisher, NullEventPublisher>();
        return services.BuildServiceProvider();
    }

    private async Task<LeaseEntity> SeedActiveLeaseAsync(
        DhcpScopeEntity scopeEntity,
        string clientIdentifier,
        string ipAddress,
        DateTimeOffset leaseExpiresAtUtc
    )
    {
        LeaseEntity lease = new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            ScopeId = scopeEntity.Id,
            ScopeName = scopeEntity.Name,
            ClientIdentifier = clientIdentifier,
            IpAddress = ipAddress,
            State = LeaseStateEnum.Active,
            LeaseObtainedAtUtc = DateTimeOffset.UtcNow.AddHours(-1),
            LeaseExpiresAtUtc = leaseExpiresAtUtc,
        };

        await using AsyncServiceScope scope = _host.Host.Services.CreateAsyncScope();
        ILeaseRepository repository = scope.ServiceProvider.GetRequiredService<ILeaseRepository>();
        await repository.AddAsync(lease);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return lease;
    }

    /// <summary>
    ///     This method finds the <see cref="Dhcpv4LeaseExpirySweepService" /> among the registered
    ///     <see cref="IHostedService" /> instances, since <c>AddHostedService</c> does not register
    ///     it under its own type, as
    ///     <c>Ninlil.Dns.Server.Notifications.Tests.NotificationDeliveryRetrySweepServiceTests.GetSweepService</c>
    ///     does.
    /// </summary>
    private Dhcpv4LeaseExpirySweepService GetSweepService() =>
        _host
            .Host.Services.GetServices<IHostedService>()
            .OfType<Dhcpv4LeaseExpirySweepService>()
            .Single();

    /// <summary>This class is a dispatch proxy that hands every call to <see cref="Handler" />.</summary>
    public class DelegateProxy : DispatchProxy
    {
        /// <summary>This property is the function that answers each call.</summary>
        public Func<MethodInfo, object[], object> Handler { get; set; }

        /// <inheritdoc />
        protected override object Invoke(MethodInfo targetMethod, object[] args) =>
            Handler(targetMethod, args);
    }

    /// <summary>
    ///     This class creates real scopes from the host but wraps the <see cref="ILeaseRepository" />
    ///     they resolve, so <c>onCompleted</c> runs after each of its asynchronous methods finishes.
    /// </summary>
    private sealed class InterceptingScopeFactory(
        IServiceScopeFactory inner,
        Func<MethodInfo, Task> onCompleted
    ) : IServiceScopeFactory
    {
        /// <summary>
        ///     Creates a scope whose lease repository can run test actions after a read
        ///     completes.
        /// </summary>
        public IServiceScope CreateScope()
        {
            IServiceScope scope = inner.CreateScope();
            ILeaseRepository real = scope.ServiceProvider.GetRequiredService<ILeaseRepository>();
            ILeaseRepository proxy = DispatchProxy.Create<ILeaseRepository, DelegateProxy>();
            ((DelegateProxy)(object)proxy).Handler = (method, args) =>
            {
                object result = method.Invoke(real, args);
                if (result is not Task task || !method.ReturnType.IsGenericType)
                    return result;

                return typeof(InterceptingScopeFactory)
                    .GetMethod(nameof(After), BindingFlags.Static | BindingFlags.NonPublic)!
                    .MakeGenericMethod(method.ReturnType.GetGenericArguments()[0])
                    .Invoke(null, [task, method, onCompleted]);
            };
            return new InterceptedScope(scope, proxy);
        }

        private static async Task<T> After<T>(
            Task<T> task,
            MethodInfo method,
            Func<MethodInfo, Task> onCompleted
        )
        {
            T value = await task;
            await onCompleted(method);
            return value;
        }
    }

    /// <summary>
    ///     The wrapper exposes an intercepted repository while preserving the host's other
    ///     scoped services and lifetime.
    /// </summary>
    private sealed class InterceptedScope(IServiceScope inner, ILeaseRepository repository)
        : IServiceScope,
            IServiceProvider
    {
        /// <summary>
        ///     Returns this provider so service lookups pass through repository interception.
        /// </summary>
        public IServiceProvider ServiceProvider => this;

        /// <summary>
        ///     Substitutes the wrapped lease repository and delegates other lookups to the
        ///     underlying scope.
        /// </summary>
        public object GetService(Type serviceType) =>
            serviceType == typeof(ILeaseRepository)
                ? repository
                : inner.ServiceProvider.GetService(serviceType);

        /// <summary>
        ///     Releases scoped services by disposing the underlying scope.
        /// </summary>
        public void Dispose() => inner.Dispose();
    }

    /// <summary>
    ///     The stand-in drops domain events while a failing scope exercises the sweep loop.
    /// </summary>
    private sealed class NullEventPublisher : IDnsServerEventPublisher
    {
        /// <summary>
        ///     Discards the event without writing any state.
        /// </summary>
        public void Publish(IDnsServerEvent domainEvent) { }
    }

    /// <summary>
    ///     The monitor supplies a stable sweep interval, including zero for the fallback test.
    /// </summary>
    private sealed class StaticOptionsMonitor(TimeSpan interval)
        : IOptionsMonitor<DhcpServerOptions>
    {
        /// <summary>
        ///     Holds the lease-expiry options shared by each sweep attempt.
        /// </summary>
        public DhcpServerOptions CurrentValue { get; } =
            new() { LeaseExpirySweepInterval = interval };

        /// <summary>
        ///     Returns the same options instance for every name.
        /// </summary>
        public DhcpServerOptions Get(string name) => CurrentValue;

        /// <summary>
        ///     Provides no subscription because these options stay fixed for the test.
        /// </summary>
        public IDisposable OnChange(Action<DhcpServerOptions, string> listener) => null;
    }

    /// <summary>This class counts the warnings written to the loggers it creates.</summary>
    private sealed class CountingLoggerProvider
    {
        private int _warnings;

        /// <summary>
        ///     Reads the accumulated warning count safely while background sweep attempts log.
        /// </summary>
        public int Warnings => Volatile.Read(ref _warnings);

        /// <summary>
        ///     Returns a logger that adds warnings to this provider's count.
        /// </summary>
        public ILogger<T> CreateLogger<T>() => new CountingLogger<T>(this);

        /// <summary>
        ///     The logger isolates sweep warnings from other log levels in the attempt
        ///     assertions.
        /// </summary>
        private sealed class CountingLogger<T>(CountingLoggerProvider owner) : ILogger<T>
        {
            /// <summary>
            ///     Returns no logging scope because state is tracked only by the warning
            ///     counter.
            /// </summary>
            public IDisposable BeginScope<TState>(TState state) => null;

            /// <summary>
            ///     Accepts all log levels so warning filtering happens inside the log callback.
            /// </summary>
            public bool IsEnabled(LogLevel logLevel) => true;

            /// <summary>
            ///     Increments the shared counter for Warning entries only.
            /// </summary>
            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception exception,
                Func<TState, Exception, string> formatter
            )
            {
                if (logLevel == LogLevel.Warning)
                    Interlocked.Increment(ref owner._warnings);
            }
        }
    }
}
