using System.Net;
using System.Net.Sockets;

// Define our namespace.
namespace Ninlil.Common.Valkey.Tests;

/// <summary>
///     Keeps the client's loopback endpoint stable when Docker assigns a different host port
///     to the Valkey container after a restart.
/// </summary>
internal sealed class ValkeyTcpRelay : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource shutdown = new();
    private readonly Task acceptLoop;
    private volatile DnsEndPoint target;

    /// <summary>
    ///     Starts a listener on an OS-assigned port and forwards connections to the container.
    /// </summary>
    /// <param name="target">The first mapped endpoint of the Valkey container.</param>
    public ValkeyTcpRelay(DnsEndPoint target)
    {
        this.target = target;
        listener.Start();
        acceptLoop = AcceptConnectionsAsync(shutdown.Token);
    }

    /// <summary>
    ///     Gets the address to configure in the client.
    /// </summary>
    public DnsEndPoint EndPoint =>
        new(IPAddress.Loopback.ToString(), ((IPEndPoint)listener.LocalEndpoint).Port);

    /// <summary>
    ///     Routes new connections to the container's current endpoint.
    /// </summary>
    /// <param name="endpoint">The mapped endpoint after restart.</param>
    public void ForwardTo(DnsEndPoint endpoint) => target = endpoint;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            await shutdown.CancelAsync();
            await acceptLoop;
        }
        finally
        {
            listener.Stop();
            shutdown.Dispose();
        }
    }

    private async Task AcceptConnectionsAsync(CancellationToken stoppingToken)
    {
        List<Task> connections = [];

        try
        {
            while (true)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(stoppingToken);
                connections.Add(ForwardAsync(client, target, stoppingToken));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            await Task.WhenAll(connections);
        }
    }

    private static async Task ForwardAsync(
        TcpClient client,
        DnsEndPoint destination,
        CancellationToken stoppingToken
    )
    {
        using (client)
        using (TcpClient server = new())
        {
            try
            {
                await server.ConnectAsync(destination.Host, destination.Port, stoppingToken);
                using CancellationTokenSource copies =
                    CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                NetworkStream outgoing = client.GetStream();
                NetworkStream incoming = server.GetStream();
                Task requests = outgoing.CopyToAsync(incoming, copies.Token);
                Task replies = incoming.CopyToAsync(outgoing, copies.Token);

                // When the container stops, EOF on its stream must also close the client socket.
                await Task.WhenAny(requests, replies);
                await copies.CancelAsync();
                await Task.WhenAll(requests, replies);
            }
            catch (Exception exception)
                when (exception is SocketException or IOException or OperationCanceledException)
            {
                // A connection to the stopped server ends while the relay continues listening.
            }
        }
    }
}
