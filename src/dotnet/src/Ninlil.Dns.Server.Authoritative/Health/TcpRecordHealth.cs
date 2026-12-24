using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Hosting;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Health;

/// <summary>
///     Checks only the endpoints in the operator's startup list. DNS queries read the last
///     fresh result without starting a connection or waiting for the monitor.
/// </summary>
internal sealed class TcpRecordHealth(IReadOnlyList<IPEndPoint> endpoints, TimeProvider clock)
    : BackgroundService,
        IRecordHealth
{
    private const int MaximumConcurrentChecks = 4;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SweepDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumResultAge = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<IPAddress, long> healthyTimestamps = new();

    /// <inheritdoc />
    public bool IsHealthy(IPAddress address) =>
        healthyTimestamps.TryGetValue(address, out long timestamp)
        && clock.GetElapsedTime(timestamp) < MaximumResultAge;

    /// <summary>Refreshes the results without overlapping sweeps.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (endpoints.Count > 0 && !stoppingToken.IsCancellationRequested)
        {
            await CheckOnceAsync(stoppingToken);
            await Task.Delay(SweepDelay, clock, stoppingToken);
        }
    }

    /// <summary>Checks each configured endpoint with bounded concurrency.</summary>
    internal Task CheckOnceAsync(CancellationToken stoppingToken) =>
        Parallel.ForEachAsync(
            endpoints,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = MaximumConcurrentChecks,
                CancellationToken = stoppingToken,
            },
            CheckAsync
        );

    private async ValueTask CheckAsync(IPEndPoint endpoint, CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(ConnectTimeout, clock);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken,
            timeout.Token
        );
        try
        {
            using var socket = new Socket(
                endpoint.AddressFamily,
                SocketType.Stream,
                ProtocolType.Tcp
            );
            await socket.ConnectAsync(endpoint, deadline.Token);
            healthyTimestamps[endpoint.Address] = clock.GetTimestamp();
        }
        catch (SocketException)
        {
            healthyTimestamps.TryRemove(endpoint.Address, out _);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            healthyTimestamps.TryRemove(endpoint.Address, out _);
        }
    }
}
