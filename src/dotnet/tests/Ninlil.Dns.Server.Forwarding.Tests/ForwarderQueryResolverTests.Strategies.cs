using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Forwarding.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding.Tests;

/// <summary>
///     These tests use two scripted upstreams to control completion order and observe
///     cancellation without sending any packets.
/// </summary>
public sealed partial class ForwarderQueryResolverTests
{
    /// <summary>Routes a query to a test's asynchronous script for the chosen upstream.</summary>
    private sealed class RacingClient(
        Func<string, DnsMessage, CancellationToken, Task<DnsMessage>> send
    ) : IUpstreamForwarderClient
    {
        /// <inheritdoc />
        public UpstreamForwarderProtocolEnum Protocol => UpstreamForwarderProtocolEnum.Plain;

        /// <inheritdoc />
        public Task<DnsMessage> ForwardAsync(
            UpstreamForwarderDefinition definition,
            DnsMessage query,
            CancellationToken stoppingToken = default
        ) => send(definition.OriginalDefinitionString, query, stoppingToken);
    }

    /// <summary>The faster reply wins and the first configured server sees cancellation.</summary>
    [Fact]
    public async Task Resolve_WithParallelStrategy_ReturnsTheFirstAnswer()
    {
        await SeedForwarderAsync("192.0.2.10", sortOrder: 0, name: "Slow");
        await SeedForwarderAsync("192.0.2.11", sortOrder: 1, name: "Fast");
        Task slow = Task.CompletedTask;
        RacingClient client = new(
            async (address, request, stoppingToken) =>
            {
                if (address == "192.0.2.10")
                {
                    slow = Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                    await slow;
                }
                return DnsMessageReader.Read(BuildPositiveResponse(IPAddress.Parse(address)));
            }
        );
        ForwardingOptions options = new()
        {
            Enable = true,
            FailoverStrategy = ForwarderFailoverStrategyEnum.Parallel,
        };
        ForwarderQueryResolver resolver = CreateResolver(options, forwarderClients: [client]);
        DnsQueryContext context = BuildContext(BuildQuery(42, "example.com."));
        DnsQueryResolution result = await resolver.TryResolveAsync(context);
        Assert.Equal(IPAddress.Parse("192.0.2.11"), FirstAnswerAddress(result.Response));
        Assert.Equal("Fast", context.Outcome.Upstream);
        Assert.Equal(42, result.Response.Id);
        Assert.True(slow.IsCanceled);
    }

    /// <summary>A fast failure leaves slower candidates eligible, including NXDOMAIN.</summary>
    [Theory]
    [InlineData(DnsResponseCodeEnum.NxDomain, true)]
    [InlineData(DnsResponseCodeEnum.ServerFailure, false)]
    public async Task Resolve_WithParallelStrategy_RejectsFailedReplies(
        DnsResponseCodeEnum code,
        bool handled
    )
    {
        await SeedForwarderAsync("192.0.2.10", sortOrder: 0);
        await SeedForwarderAsync("192.0.2.11", sortOrder: 1);
        RacingClient client = new(
            async (address, request, stoppingToken) =>
            {
                if (address == "192.0.2.10")
                    throw new IOException("No upstream response.");
                await Task.Yield();
                return new DnsMessage { IsResponse = true, ResponseCode = code };
            }
        );
        ForwardingOptions options = new()
        {
            Enable = true,
            FailoverStrategy = ForwarderFailoverStrategyEnum.Parallel,
        };
        ForwarderQueryResolver resolver = CreateResolver(options, forwarderClients: [client]);
        DnsQueryResolution result = await resolver.TryResolveAsync(
            BuildContext(BuildQuery(43, "example.com."))
        );
        Assert.Equal(handled, result.IsHandled);
        if (handled)
            Assert.Equal(code, result.Response.ResponseCode);
    }

    /// <summary>Cancellation interrupts the whole race without returning a fallback answer.</summary>
    [Fact]
    public async Task Resolve_WithParallelStrategy_CallerCancellationStopsBothServers()
    {
        await SeedForwarderAsync("192.0.2.10", sortOrder: 0);
        await SeedForwarderAsync("192.0.2.11", sortOrder: 1);
        using CancellationTokenSource caller = new();
        int started = 0;
        ConcurrentDictionary<string, Task> requests = new();
        RacingClient client = new(
            async (address, request, stoppingToken) =>
            {
                // Observe the delay itself. Its continuation can dispose a separate
                // cancellation registration before that callback gets a turn.
                Task pending = Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                requests[address] = pending;
                if (Interlocked.Increment(ref started) == 2)
                    caller.Cancel();
                await pending;
                return null;
            }
        );
        ForwardingOptions options = new()
        {
            Enable = true,
            FailoverStrategy = ForwarderFailoverStrategyEnum.Parallel,
        };
        ForwarderQueryResolver resolver = CreateResolver(options, forwarderClients: [client]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await resolver.TryResolveAsync(
                BuildContext(BuildQuery(44, "example.com.")),
                caller.Token
            )
        );
        Assert.Equal(2, requests.Count);
        Assert.True(requests["192.0.2.10"].IsCanceled);
        Assert.True(requests["192.0.2.11"].IsCanceled);
    }

    /// <summary>After failover, a measured server takes priority over an unmeasured one.</summary>
    [Fact]
    public async Task Resolve_WithFastestResponse_UsesTheMeasuredServerFirst()
    {
        await SeedForwarderAsync("192.0.2.10", sortOrder: 0);
        await SeedForwarderAsync("192.0.2.11", sortOrder: 1);
        List<string> attempts = [];
        RacingClient client = new(
            (address, request, stoppingToken) =>
            {
                attempts.Add(address);
                if (attempts.Count == 1)
                    throw new IOException("No reply.");
                return Task.FromResult(
                    DnsMessageReader.Read(BuildPositiveResponse(IPAddress.Parse(address)))
                );
            }
        );
        ForwardingOptions options = new()
        {
            Enable = true,
            FailoverStrategy = ForwarderFailoverStrategyEnum.FastestResponse,
        };
        ForwarderQueryResolver resolver = CreateResolver(options, forwarderClients: [client]);
        for (ushort id = 1; id <= 2; id++)
        {
            DnsQueryResolution result = await resolver.TryResolveAsync(
                BuildContext(BuildQuery(id, "example.com."))
            );
            Assert.Equal(IPAddress.Parse("192.0.2.11"), FirstAnswerAddress(result.Response));
        }
        Assert.Equal(["192.0.2.10", "192.0.2.11", "192.0.2.11"], attempts);
    }

    /// <summary>A fast invalid reply cannot win or populate the cache ahead of a valid reply.</summary>
    [Fact]
    public async Task Resolve_WithParallelStrategy_ValidatesBeforeChoosingAndCachingTheWinner()
    {
        await SeedForwarderAsync("192.0.2.10", sortOrder: 0, name: "Invalid");
        await SeedForwarderAsync("192.0.2.11", sortOrder: 1, name: "Valid");
        DnssecEnvironment environment = new();
        TaskCompletionSource validating = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RacingClient client = new(
            async (address, request, stoppingToken) =>
            {
                DnsMessage reply = await environment.Upstream.ForwardAsync(
                    Forwarder(address),
                    request,
                    stoppingToken
                );
                if (request.Questions[0].Type != A)
                    validating.TrySetResult();
                else if (address == "192.0.2.10")
                    CorruptSignature(reply, A);
                else
                    await validating.Task.WaitAsync(stoppingToken);
                return reply;
            }
        );
        _cachingForwardingOptions.FailoverStrategy = ForwarderFailoverStrategyEnum.Parallel;
        ForwarderQueryResolver resolver = CreateResolver(
            _cachingForwardingOptions,
            environment.Options,
            environment.Validator,
            CreateResponseCache(),
            [client],
            recursiveMonitor: environment.Monitor,
            insecureDomains: environment.InsecureDomains
        );
        DnsQueryContext Query() =>
            BuildContext(BuildClientQuery("www.example.com", dnssecOk: true));
        DnsQueryContext first = Query();
        Assert.True((await resolver.TryResolveAsync(first)).Response.AuthenticData);
        Assert.Equal("Valid", first.Outcome.Upstream);
        DnsQueryContext second = Query();
        Assert.True((await resolver.TryResolveAsync(second)).Response.AuthenticData);
        Assert.Equal(DnsAnswerSourceEnum.Cache, second.Outcome.AnswerSource);
        Assert.Equal(2, environment.Upstream.AnswerQueries.Count);
    }

    /// <summary>Repeatedly failing validation must exclude even a fast server from rotation.</summary>
    [Fact]
    public async Task Resolve_WithFastestResponse_RejectsRepeatedInvalidAnswers()
    {
        await SeedForwarderAsync("192.0.2.10", sortOrder: 0);
        DnssecEnvironment environment = new();
        environment.Upstream.Tamper = reply => CorruptSignature(reply, A);
        ForwardingOptions options = new()
        {
            Enable = true,
            FailoverStrategy = ForwarderFailoverStrategyEnum.FastestResponse,
        };
        // Only inline query results contribute here. No background probe loop is running.
        using ForwarderHealthTracker tracker = new(
            [environment.Upstream],
            new StaticOptionsMonitor<ForwardingOptions>(options),
            NullLogger<ForwarderHealthTracker>.Instance,
            null,
            null
        );
        ForwarderQueryResolver resolver = CreateResolver(
            options,
            environment.Options,
            environment.Validator,
            forwarderClients: [environment.Upstream],
            recursiveMonitor: environment.Monitor,
            insecureDomains: environment.InsecureDomains,
            healthTracker: tracker
        );
        for (int i = 0; i < ForwarderHealthTracker.UnhealthyAfterConsecutiveFailures; i++)
        {
            DnsQueryResolution result = await resolver.TryResolveAsync(
                BuildContext(BuildClientQuery("www.example.com", dnssecOk: true))
            );
            Assert.False(result.IsHandled);
        }
        Assert.False(tracker.IsHealthy("192.0.2.10"));
    }
}
