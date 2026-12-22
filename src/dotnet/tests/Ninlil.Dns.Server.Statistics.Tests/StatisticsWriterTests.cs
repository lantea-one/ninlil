using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Statistics.Tests;

/// <summary>
///     Exercises the statistics writer's lifecycle without a database or a network listener.
/// </summary>
public sealed class StatisticsWriterTests
{
    /// <summary>
    ///     A late stop during host teardown must return without flushing into disposed services.
    /// </summary>
    [Fact]
    public async Task StopAsync_AfterDispose_DoesNotAttemptToFlush()
    {
        using ServiceProvider services = new ServiceCollection().BuildServiceProvider();
        IOptions<StatisticsOptions> options = Options.Create(new StatisticsOptions());
        StatisticsWriter writer = new(
            new DnsStatisticsAccumulator(options),
            services.GetRequiredService<IServiceScopeFactory>(),
            new StatisticsNodeIdentity(Guid.NewGuid()),
            options,
            TimeProvider.System,
            NullLogger<StatisticsWriter>.Instance
        );

        writer.Dispose();

        Exception error = await Record.ExceptionAsync(() =>
            writer.StopAsync(CancellationToken.None)
        );
        Assert.Null(error);
    }

    /// <summary>
    ///     A normal stop must let the detached periodic batch reach storage before it returns.
    /// </summary>
    [Fact]
    public async Task StopAsync_DuringPeriodicWrite_LetsDetachedBatchFinish()
    {
        DelayedTopRepository repository = new();
        using ServiceProvider services = new ServiceCollection()
            .AddSingleton<IDnsQueryTopItemRepository>(repository)
            .BuildServiceProvider();
        IOptions<StatisticsOptions> options = Options.Create(
            new StatisticsOptions { FlushInterval = TimeSpan.FromMilliseconds(1) }
        );
        DnsStatisticsAccumulator accumulator = new(options);
        using StatisticsWriter writer = new(
            accumulator,
            services.GetRequiredService<IServiceScopeFactory>(),
            new StatisticsNodeIdentity(Guid.NewGuid()),
            options,
            TimeProvider.System,
            NullLogger<StatisticsWriter>.Instance
        );
        accumulator.Record(
            new DnsQueryAnsweredEvent(
                DateTimeOffset.UtcNow,
                DnsTransportProtocolEnum.Udp,
                IPAddress.Loopback,
                "example.test.",
                DnsResourceRecordTypeEnum.A,
                DnsResponseCodeEnum.NoError,
                1
            ),
            QueryLogPrivacyLevelEnum.Full
        );

        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        await writer.StartAsync(deadline.Token);
        try
        {
            await repository.Entered.Task.WaitAsync(deadline.Token);
            Task stop = writer.StopAsync(deadline.Token);
            repository.Release.TrySetResult();
            await stop;
            Assert.Contains(
                repository.Written,
                item =>
                    item.Kind == DnsQueryTopKindEnum.Domain
                    && item.Key == "example.test."
                    && item.Count == 1
            );
        }
        finally
        {
            repository.Release.TrySetResult();
        }
    }

    /// <summary>
    ///     Holds a top-item write open until the test requests shutdown.
    /// </summary>
    private sealed class DelayedTopRepository : IDnsQueryTopItemRepository
    {
        /// <summary>Signals that the writer has entered the fake persistence call.</summary>
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Holds persistence until the test permits it to complete.</summary>
        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Exposes the top-item increments after the suspended write completes.</summary>
        public IReadOnlyCollection<DnsQueryTopIncrement> Written { get; private set; } = [];

        /// <inheritdoc />
        public async Task AddAsync(
            IReadOnlyCollection<DnsQueryTopIncrement> increments,
            CancellationToken stoppingToken = default
        )
        {
            Entered.SetResult();
            await Release.Task.WaitAsync(stoppingToken);
            stoppingToken.ThrowIfCancellationRequested();
            Written = increments;
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<DnsQueryTopItem>> TopAsync(
            DnsQueryTopKindEnum kind,
            DateTimeOffset fromUtc,
            DateTimeOffset toUtc,
            int take,
            Guid? nodeId,
            CancellationToken stoppingToken = default
        ) => throw new NotSupportedException();

        /// <inheritdoc />
        public Task<long> DeleteOlderThanAsync(
            DateTimeOffset cutoffUtc,
            CancellationToken stoppingToken = default
        ) => Task.FromResult(0L);
    }
}
