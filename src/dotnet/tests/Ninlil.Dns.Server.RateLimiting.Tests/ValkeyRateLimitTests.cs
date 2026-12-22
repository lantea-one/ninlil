using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Ninlil.Common.Valkey;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.EngineHosts;
using Ninlil.Dns.Server.Core.AccessControl;
using Ninlil.Dns.Server.Core.RateLimiting;
using Ninlil.Dns.Server.RateLimiting.Extension;
using Ninlil.Dns.Server.RateLimiting.Tests.Fakes;
using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Dns.Server.RateLimiting.Tests;

/// <summary>
///     Exercises the hosted shared DNS limit with controlled counters or a Valkey container.
///     A controlled clock lets tests advance through exact shared window boundaries.
/// </summary>
public sealed class ValkeyRateLimitTests
{
    private static readonly IPAddress Client = IPAddress.Parse("192.0.2.63");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>An over-budget shared total blocks an IP with unused local tokens.</summary>
    [Fact]
    public async Task TryAcquire_WhenPeerSpendExceedsTheWindow_DeniesUntilTheWindowEnds()
    {
        FakeClock clock = new();
        CounterConnection connection = new() { PeerSpend = 100 };
        using IHost host = BuildHost(clock, connection);
        await host.StartAsync();
        IDnsRateLimiter limiter = host.Services.GetRequiredService<IDnsRateLimiter>();

        await WaitUntilAsync(() => connection.DatabaseRequests > 0);
        Assert.True(await limiter.TryAcquireAsync(Client));
        await WaitUntilAsync(() => connection.Counts.Keys.Any(IsIpCounter));

        Assert.True(await WaitForIpDenialAsync(limiter));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await limiter.TryAcquireAsync(Client));
    }

    /// <summary>Independent workers detect paced spend from two peers before the IP window ends.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 50)]
    [InlineData(25, 75)]
    [InlineData(1, 99)]
    public async Task TryAcquire_TwoNodesPacedAtSixtyPercent_DenyWithinTheSameWindow(
        int firstPhase,
        int secondPhase
    )
    {
        FakeClock clock = new();
        CounterConnection firstConnection = new();
        CounterConnection secondConnection = new(counts: firstConnection.Counts);
        using IHost first = BuildHost(clock, firstConnection);
        using IHost second = BuildHost(clock, secondConnection);
        ValkeyRateLimitSynchroniser firstWorker = GetSynchroniser(first);
        ValkeyRateLimitSynchroniser secondWorker = GetSynchroniser(second);
        IDnsRateLimiter firstLimiter = first.Services.GetRequiredService<IDnsRateLimiter>();
        IDnsRateLimiter secondLimiter = second.Services.GetRequiredService<IDnsRateLimiter>();
        int cadence = (int)ValkeyRateLimitSynchroniser.SampleInterval.TotalMilliseconds;
        bool firstDenied = false;
        bool secondDenied = false;
        int step = 0;

        // Both nodes already see the store at the start of the measured second.
        await firstWorker.SynchroniseAsync(includeSubnets: false, CancellationToken.None);
        await secondWorker.SynchroniseAsync(includeSubnets: false, CancellationToken.None);

        for (int elapsed = 0; elapsed < 1000; elapsed++)
        {
            if (elapsed >= firstPhase && (elapsed - firstPhase) % cadence == 0)
                await firstWorker.SynchroniseAsync(includeSubnets: false, CancellationToken.None);
            if (elapsed >= secondPhase && (elapsed - secondPhase) % cadence == 0)
                await secondWorker.SynchroniseAsync(includeSubnets: false, CancellationToken.None);

            // Each node offers 60 evenly paced queries in one 100-query window.
            if (step < 60 && elapsed == (step * 1000 + 59) / 60)
            {
                firstDenied |= !await firstLimiter.TryAcquireAsync(Client);
                secondDenied |= !await secondLimiter.TryAcquireAsync(Client);
                step++;
            }
            clock.Advance(TimeSpan.FromMilliseconds(1));
        }

        Assert.Equal(60, step);
        Assert.True(
            firstDenied,
            "The first node still allowed traffic at the end of the over-budget window."
        );
        Assert.True(
            secondDenied,
            "The second node still allowed traffic at the end of the over-budget window."
        );
        Assert.True(await firstLimiter.TryAcquireAsync(Client));
        Assert.True(await secondLimiter.TryAcquireAsync(Client));
    }

    /// <summary>A server error clears existing shared denials without discarding local limits.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TryAcquire_WhenTheStoreThrows_ClearsSharedDenialAndKeepsLocalLimits(
        bool clientCommandDisabled
    )
    {
        FakeClock clock = new();
        CounterConnection connection = new() { PeerSpend = 100 };
        using IHost host = BuildHost(clock, connection);
        await host.StartAsync();
        IDnsRateLimiter limiter = host.Services.GetRequiredService<IDnsRateLimiter>();

        await WaitUntilAsync(() => connection.DatabaseRequests > 0);
        Assert.True(await limiter.TryAcquireAsync(Client));
        Assert.True(await WaitForIpDenialAsync(limiter));

        // A different active IP elicits a failed store command in the same window.
        connection.ClientCommandDisabled = clientCommandDisabled;
        connection.Fail = true;
        IPAddress otherClient = IPAddress.Parse("192.0.2.81");
        Assert.True(await limiter.TryAcquireAsync(otherClient));
        await WaitUntilAsync(() => connection.Errors > 0);
        await WaitUntilAsync(() => limiter.TryAcquireAsync(Client).Result);

        // The shared failure still permits the node-local limit to reject this subnet.
        for (int i = 0; i < 100; i++)
            Assert.Equal(
                DnsSubnetRateLimitDecisionEnum.Allow,
                await limiter.CheckSubnetLimitAsync(otherClient, isUdp: false)
            );

        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Drop,
            await limiter.CheckSubnetLimitAsync(otherClient, isUdp: false)
        );
        Assert.False(
            host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested
        );
    }

    /// <summary>UDP shared limits truncate according to policy and do not exhaust the TCP window.</summary>
    [Fact]
    public async Task CheckSubnetLimit_WhenUdpPeerSpendExceedsTheWindow_TruncatesOnlyUdp()
    {
        CounterConnection connection = new() { UdpPeerSpend = 100 };
        using IHost host = BuildHost(new FakeClock(), connection);
        await host.StartAsync();
        IDnsRateLimiter limiter = host.Services.GetRequiredService<IDnsRateLimiter>();
        await WaitUntilAsync(() => connection.DatabaseRequests > 0);
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(Client, isUdp: true)
        );
        await WaitUntilAsync(() => connection.Counts.Count > 0);

        DnsSubnetRateLimitDecisionEnum decision = DnsSubnetRateLimitDecisionEnum.Allow;
        // The probe count stays below the local limit even if the peer overage is never applied.
        for (int i = 0; i < 40 && decision == DnsSubnetRateLimitDecisionEnum.Allow; i++)
        {
            decision = await limiter.CheckSubnetLimitAsync(Client, isUdp: true);
            if (decision == DnsSubnetRateLimitDecisionEnum.Allow)
                await Task.Delay(50);
        }
        Assert.Equal(DnsSubnetRateLimitDecisionEnum.RespondTruncated, decision);
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(Client, isUdp: false)
        );
    }

    /// <summary>Access rules keep bypassed clients out of both shared counter families.</summary>
    [Fact]
    public async Task TryAcquireAndCheckSubnetLimit_WhenBypassed_LeaveSharedStoreUntouched()
    {
        CounterConnection connection = new();
        FakeDnsAccessControlEngine accessControl = new(
            DnsAccessControlCapabilityEnum.RateLimitBypass
        );
        accessControl.Grant(Client);
        using IHost host = BuildHost(new FakeClock(), connection, accessControl: accessControl);
        await host.StartAsync();
        IDnsRateLimiter limiter = host.Services.GetRequiredService<IDnsRateLimiter>();
        await WaitUntilAsync(() => connection.DatabaseRequests > 0);

        Assert.True(await limiter.TryAcquireAsync(Client));
        Assert.Equal(
            DnsSubnetRateLimitDecisionEnum.Allow,
            await limiter.CheckSubnetLimitAsync(Client, isUdp: true)
        );
        Assert.True(await limiter.TryAcquireAsync(IPAddress.Parse("198.51.100.5")));
        await WaitUntilAsync(() => connection.Counts.Count > 0);

        Assert.Contains("198.51.100.5", Assert.Single(connection.Counts.Keys));
    }

    /// <summary>Without explicit opt-in the limiter leaves Valkey out of query handling.</summary>
    [Fact]
    public async Task TryAcquire_WhenSharingIsDisabled_DoesNotStartTheSynchroniser()
    {
        CounterConnection connection = new();
        using IHost host = BuildHost(new FakeClock(), connection, enableSharing: false);
        await host.StartAsync();
        IDnsRateLimiter limiter = host.Services.GetRequiredService<IDnsRateLimiter>();

        Assert.True(await limiter.TryAcquireAsync(Client));
        Assert.DoesNotContain(
            host.Services.GetServices<IHostedService>(),
            service => service.GetType().Name == "ValkeyRateLimitSynchroniser"
        );
        Assert.Equal(0, connection.DatabaseRequests);
    }

    /// <summary>Only an explicitly blank namespace prevents shared-rate-limit registration.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData("   ", false)]
    [InlineData("", false)]
    [InlineData("isolated", true)]
    public void Configure_KeyPrefix_KeepsOnlyNonblankNamespaces(string prefix, bool shouldShare)
    {
        using IHost host = BuildHost(new FakeClock(), new CounterConnection(), keyPrefix: prefix);

        Assert.Equal(
            shouldShare,
            host.Services.GetServices<IHostedService>().OfType<ValkeyRateLimitSynchroniser>().Any()
        );
    }

    /// <summary>Two nodes exceed their shared IP budget while each spends only 60 per cent locally.</summary>
    [Fact]
    [Trait("Category", "RequiresDocker")]
    public async Task TryAcquire_TwoNodesAtSixtyPercent_EachObservesTheSharedOverage()
    {
        await using ValkeyHost valkey = new();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(60));
        await valkey.StartAsync(deadline.Token);
        FakeClock clock = new();
        using ConnectionMultiplexer first = await ConnectionMultiplexer.ConnectAsync(
            valkey.ConnectionString
        );
        using ConnectionMultiplexer second = await ConnectionMultiplexer.ConnectAsync(
            valkey.ConnectionString
        );
        CounterConnection firstConnection = new(first.GetDatabase());
        CounterConnection secondConnection = new(second.GetDatabase());
        using IHost firstHost = BuildHost(clock, firstConnection);
        using IHost secondHost = BuildHost(clock, secondConnection);
        await firstHost.StartAsync(deadline.Token);
        await secondHost.StartAsync(deadline.Token);
        IDnsRateLimiter firstLimiter = firstHost.Services.GetRequiredService<IDnsRateLimiter>();
        IDnsRateLimiter secondLimiter = secondHost.Services.GetRequiredService<IDnsRateLimiter>();

        await WaitUntilAsync(() =>
            firstConnection.DatabaseRequests > 0 && secondConnection.DatabaseRequests > 0
        );
        for (int i = 0; i < 60; i++)
            Assert.True(await firstLimiter.TryAcquireAsync(Client));

        RedisKey key = firstConnection.Key(
            $"rl:ip:{Client}:{clock.GetUtcNow().ToUnixTimeMilliseconds()}"
        );
        IDatabase database = first.GetDatabase();
        await WaitUntilAsync(() => (long)database.StringGet(key) == 60);
        for (int i = 0; i < 60; i++)
            Assert.True(await secondLimiter.TryAcquireAsync(Client));

        await WaitUntilAsync(() => (long)database.StringGet(key) == 120);
        Assert.InRange(
            (await database.KeyTimeToLiveAsync(key)).Value,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(2)
        );
        Assert.True(
            await WaitForIpDenialAsync(firstLimiter),
            "The first node must read a total even after its spend has been flushed."
        );
        Assert.True(await WaitForIpDenialAsync(secondLimiter));
    }

    private static IHost BuildHost(
        FakeClock clock,
        CounterConnection connection,
        bool enableSharing = true,
        IDnsAccessControlEngine accessControl = null,
        string keyPrefix = null
    )
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string>
            {
                ["Valkey:ConnectionString"] = "localhost",
                ["Valkey:EnableSharedRateLimit"] = enableSharing ? "true" : "false",
                ["DnsServer:RateLimiting:Enable"] = "true",
                ["DnsServer:RateLimiting:QueriesPerSecond"] = "100",
                ["DnsServer:RateLimiting:BurstSize"] = "10000",
                ["DnsServer:RateLimiting:SubnetTcpQueryLimit"] = "100",
                ["DnsServer:RateLimiting:SubnetUdpQueryLimit"] = "100",
                ["DnsServer:RateLimiting:SubnetTruncatePercentage"] = "100",
            }
        );
        if (keyPrefix is not null)
            builder.Configuration["Valkey:KeyPrefix"] = keyPrefix;
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton<IValkeyConnection>(connection);
        if (accessControl is not null)
            builder.Services.AddSingleton(accessControl);
        builder.Services.AddNinlilDnsServerRateLimiting(builder.Configuration);
        return builder.Build();
    }

    private static ValkeyRateLimitSynchroniser GetSynchroniser(IHost host) =>
        host.Services.GetServices<IHostedService>().OfType<ValkeyRateLimitSynchroniser>().Single();

    private static bool IsIpCounter(string key) =>
        key.Contains(":rl:ip:", StringComparison.Ordinal);

    private static async Task<bool> WaitForIpDenialAsync(IDnsRateLimiter limiter)
    {
        using CancellationTokenSource deadline = new(Timeout);
        while (!deadline.IsCancellationRequested)
        {
            if (!await limiter.TryAcquireAsync(Client))
                return true;
            await Task.Delay(50);
        }
        return false;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource deadline = new(Timeout);
        while (!deadline.IsCancellationRequested)
        {
            if (condition())
                return;
            await Task.Delay(20);
        }
        Assert.Fail("The expected shared rate limiter activity did not occur.");
    }

    /// <summary>A clock that holds wall time in one shared counter window until advanced.</summary>
    private sealed class FakeClock : TimeProvider
    {
        private long ticks = new DateTimeOffset(2025, 7, 1, 12, 0, 0, TimeSpan.Zero).Ticks;

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => new(Volatile.Read(ref ticks), TimeSpan.Zero);

        /// <summary>Advances wall time without waiting for a real window boundary.</summary>
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }

    /// <summary>Connects the limiter to a local counter fake or the database of a test container.</summary>
    private sealed class CounterConnection : IValkeyConnection
    {
        private readonly IDatabase database;
        private const string Prefix = "test";
        private int databaseRequests;
        private int errors;
        private volatile bool fail;

        /// <summary>
        ///     Uses the supplied database and counter store or creates in-memory substitutes for the
        ///     test.
        /// </summary>
        public CounterConnection(
            IDatabase database = null,
            ConcurrentDictionary<string, long> counts = null
        )
        {
            Counts = counts ?? new();
            if (database is null)
            {
                database = DispatchProxy.Create<IDatabase, CounterDatabase>();
                ((CounterDatabase)database).SetCounter(Execute);
            }
            this.database = database;
        }

        /// <inheritdoc />
        public bool IsConnected => true;

        /// <inheritdoc />
        public ISubscriber Subscriber => throw new NotSupportedException();

        /// <inheritdoc />
        public IDatabase Database
        {
            get
            {
                Interlocked.Increment(ref databaseRequests);
                return database;
            }
        }

        /// <inheritdoc />
        public event EventHandler Reconnected
        {
            add { }
            remove { }
        }

        /// <summary>Count of worker attempts to obtain a database handle.</summary>
        public int DatabaseRequests => Volatile.Read(ref databaseRequests);

        /// <summary>Count of failed fake commands.</summary>
        public int Errors => Volatile.Read(ref errors);

        /// <summary>The spend from a peer for each IP.</summary>
        public int PeerSpend { get; init; }

        /// <summary>The spend from a peer for each UDP subnet.</summary>
        public int UdpPeerSpend { get; init; }

        /// <summary>Forces fake commands to fail until cleared by the test.</summary>
        public bool Fail
        {
            get => fail;
            set => fail = value;
        }

        /// <summary>Simulates a command disabled by the local client command map.</summary>
        public bool ClientCommandDisabled { get; set; }

        /// <summary>Records the spend each fake counter observes.</summary>
        public ConcurrentDictionary<string, long> Counts { get; }

        /// <inheritdoc />
        public string Key(string suffix) => $"{Prefix}:{suffix}";

        /// <summary>
        ///     Updates the fixture counter and includes simulated peer spend, or throws the configured
        ///     failure.
        /// </summary>
        public long Execute(string key, long delta)
        {
            if (Fail)
            {
                Interlocked.Increment(ref errors);
                if (ClientCommandDisabled)
                    throw new RedisCommandException("A fake disabled client command.");
                throw new RedisServerException(
                    RedisErrorKind.UnknownError,
                    CommandFlags.None,
                    "A fake shared store failure."
                );
            }

            long count = Counts.AddOrUpdate(key, delta, (_, current) => current + delta);
            return count
                + (
                    IsIpCounter(key) ? PeerSpend
                    : key.Contains(":udp:", StringComparison.Ordinal) ? UdpPeerSpend
                    : 0
                );
        }
    }

    /// <summary>Adapts the fake counter to the client's asynchronous script call.</summary>
    public class CounterDatabase : DispatchProxy
    {
        private Func<string, long, long> execute;

        /// <summary>Configures the counter function supplied by the test connection.</summary>
        public void SetCounter(Func<string, long, long> counter) => execute = counter;

        /// <inheritdoc />
        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            if (targetMethod.Name != nameof(IDatabase.ScriptEvaluateAsync))
                throw new NotSupportedException(targetMethod.Name);
            string key = ((RedisKey[])args[1])[0];
            long delta = (long)((RedisValue[])args[2])[0];
            long count = execute(key, delta);
            return Task.FromResult(RedisResult.Create((RedisValue)count));
        }
    }
}
