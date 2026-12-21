using System.Net;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

// Define our namespace.
namespace Ninlil.Dns.Data.EngineHosts;

/// <summary>
///     Runs a Valkey container on an OS-assigned host port for integration tests and benchmarks.
/// </summary>
public sealed class ValkeyHost : IAsyncDisposable
{
    /// <summary>
    ///     The image shared by Valkey integration tests and benchmarks.
    /// </summary>
    internal const string Image =
        "docker.io/valkey/valkey:8.1-alpine@sha256:bed06242130285d540e3ab29a3a4128b72a05aeef0753d89320d5c1bd9a3998f";

    private const int Port = 6379;

    private IContainer container;
    private bool started;
    private readonly string password = Guid.NewGuid().ToString("N");

    /// <summary>
    ///     Creates a host whose mapped port requires a password because Docker can expose it
    ///     on interfaces other than loopback.
    /// </summary>
    public ValkeyHost() => container = CreateContainer();

    private IContainer CreateContainer() =>
        new ContainerBuilder(Image)
            .WithPortBinding(Port, assignRandomHostPort: true)
            .WithCommand("valkey-server", "--requirepass", password)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilExternalTcpPortIsAvailable(Port))
            .Build();

    /// <summary>
    ///     Gets the mapped endpoint while the container runs.
    /// </summary>
    public DnsEndPoint EndPoint => new(container.Hostname, container.GetMappedPublicPort(Port));

    /// <summary>
    ///     Gets the connection string for the container's mapped endpoint.
    /// </summary>
    public string ConnectionString => BuildConnectionString(EndPoint);

    /// <summary>
    ///     Builds a connection string for an endpoint that routes to this container.
    /// </summary>
    /// <param name="endpoint">The endpoint reached by the client.</param>
    /// <returns>A StackExchange.Redis connection string with the fixture password.</returns>
    public string BuildConnectionString(DnsEndPoint endpoint)
    {
        string host =
            endpoint.Host.Contains(':') && !endpoint.Host.StartsWith('[')
                ? $"[{endpoint.Host}]"
                : endpoint.Host;
        return $"{host}:{endpoint.Port},password={password}";
    }

    /// <summary>
    ///     Starts the container and waits for its mapped port.
    /// </summary>
    /// <param name="stoppingToken">Cancels startup.</param>
    public async Task StartAsync(CancellationToken stoppingToken = default)
    {
        // Reconnection tests stop and restart the same server and must keep its data.
        if (started)
        {
            await container.StartAsync(stoppingToken);
            return;
        }

        // RootlessKit publishes the port after Docker selects it. Another listener
        // can win that race, so a retry needs a new container and random mapping.
        await ReplicatedEngineHost.RetryOnPortConflictAsync(
            _ => container.StartAsync(stoppingToken),
            async () =>
            {
                await container.DisposeAsync();
                container = CreateContainer();
            }
        );
        started = true;
    }

    /// <summary>
    ///     Stops the container while keeping it available for restart.
    /// </summary>
    /// <param name="stoppingToken">Cancels the stop request.</param>
    public Task StopAsync(CancellationToken stoppingToken = default) =>
        container.StopAsync(stoppingToken);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => container.DisposeAsync();
}
