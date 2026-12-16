using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Common.Valkey.Extension;
using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Common.Valkey.Tests;

/// <summary>
///     Exercises the window counter with absent, stalled, and disconnected command connections.
///     The sign-in integration test covers increments on a running server.
/// </summary>
public sealed class ValkeyWindowCounterTests
{
    /// <summary>Leaving Valkey unconfigured yields a missing total for local fallback.</summary>
    [Fact]
    public async Task Increment_WithoutValkey_ReturnsNoSharedCount()
    {
        using ServiceProvider services = Services(null);
        Assert.Null(
            await services
                .GetRequiredService<IValkeyWindowCounter>()
                .IncrementAsync("test:0", TimeSpan.FromSeconds(30), CancellationToken.None)
        );
    }

    /// <summary>A command without a response yields a missing total before the client's own timeout.</summary>
    [Fact]
    public async Task Increment_WhenAServerStalls_RespectsTheResponseDeadline()
    {
        StalledConnection connection = new();
        using ServiceProvider services = Services(connection);
        Task<long?> increment = services
            .GetRequiredService<IValkeyWindowCounter>()
            .IncrementAsync("test:0", TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.Null(await increment.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.False(connection.Command.Task.IsCompleted);
    }

    /// <summary>Caller timeouts cannot free slots still held by pending Valkey commands.</summary>
    [Fact]
    public async Task Increment_WhenTimedOutCommandsAreOutstanding_BoundsDatabaseWork()
    {
        StalledConnection connection = new();
        using ServiceProvider services = Services(connection);
        var counter = services.GetRequiredService<IValkeyWindowCounter>();
        var database = (StalledDatabase)connection.Database;
        for (int batch = 0; batch < 2; batch++)
        {
            var totals = await Task.WhenAll(
                Enumerable
                    .Range(0, 32)
                    .Select(i =>
                        counter.IncrementAsync(
                            $"test:{batch}:{i}",
                            TimeSpan.FromSeconds(30),
                            CancellationToken.None
                        )
                    )
            );
            Assert.All(totals, total => Assert.Null(total));
        }
        Assert.Equal(32, database.Requests);
        connection.Command.SetResult(RedisResult.Create((RedisValue)1));
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(3));
        while (
            await counter.IncrementAsync("recovered", TimeSpan.FromSeconds(30), deadline.Token)
                is null
        )
            await Task.Delay(10, deadline.Token);
        Assert.Equal(33, database.Requests);
    }

    /// <summary>Request cancellation interrupts even a command whose transport remains connected.</summary>
    [Fact]
    public async Task Increment_WhenTheRequestIsCancelled_PropagatesCancellation()
    {
        StalledConnection connection = new();
        using ServiceProvider services = Services(connection);
        using CancellationTokenSource cancel = new();
        Task<long?> increment = services
            .GetRequiredService<IValkeyWindowCounter>()
            .IncrementAsync("test:0", TimeSpan.FromSeconds(30), cancel.Token);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => increment);
    }

    /// <summary>A restricted command map leaves the local budget in force.</summary>
    [Fact]
    public async Task Increment_WhenTheCommandIsUnavailable_ReturnsNoSharedCount()
    {
        StalledConnection connection = new();
        connection.Command.SetException(new RedisCommandException("Command disabled by test."));
        using ServiceProvider services = Services(connection);
        Assert.Null(
            await services
                .GetRequiredService<IValkeyWindowCounter>()
                .IncrementAsync("test:0", TimeSpan.FromSeconds(30), CancellationToken.None)
        );
    }

    private static ServiceProvider Services(IValkeyConnection connection)
    {
        ServiceCollection services = new();
        services.AddValkey(new ConfigurationBuilder().Build());
        if (connection is not null)
            services.AddSingleton(connection);
        return services.BuildServiceProvider();
    }

    /// <summary>Supplies a connected database that accepts a command and holds its response.</summary>
    private sealed class StalledConnection : IValkeyConnection
    {
        /// <inheritdoc />
        public IDatabase Database { get; } = DispatchProxy.Create<IDatabase, StalledDatabase>();

        /// <summary>Controls the fake server response.</summary>
        public TaskCompletionSource<RedisResult> Command => ((StalledDatabase)Database).Command;

        /// <inheritdoc />
        public bool IsConnected => true;

        /// <inheritdoc />
        public ISubscriber Subscriber => throw new NotSupportedException();

        /// <inheritdoc />
        public string Key(string suffix) => $"test:{suffix}";

        /// <inheritdoc />
        public event EventHandler Reconnected
        {
            add { }
            remove { }
        }
    }

    /// <summary>Receives the database's atomic increment script and never completes the command.</summary>
    public class StalledDatabase : DispatchProxy
    {
        /// <summary>The pending response from the server.</summary>
        public TaskCompletionSource<RedisResult> Command { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>How many increments reached the database.</summary>
        public int Requests { get; private set; }

        /// <inheritdoc />
        protected override object Invoke(MethodInfo method, object[] arguments)
        {
            if (method.Name != nameof(IDatabase.ScriptEvaluateAsync))
                throw new NotSupportedException(method.Name);
            Requests++;
            return Command.Task;
        }
    }
}
