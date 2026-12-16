using System.Net.Sockets;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

// Define our namespace.
namespace Ninlil.Common.Valkey;

/// <summary>
///     Owns the client's multiplexer for the lifetime of the host. The connection starts in the
///     background so features can continue locally while Valkey is unavailable.
/// </summary>
internal sealed class ValkeyConnection(
    IOptions<ValkeyOptions> options,
    ILogger<ValkeyConnection> logger
) : BackgroundService, IValkeyConnection
{
    private volatile ConnectionMultiplexer multiplexer;

    /// <inheritdoc />
    public bool IsConnected => multiplexer?.IsConnected == true;

    /// <inheritdoc />
    public ISubscriber Subscriber => Connection.GetSubscriber();

    /// <inheritdoc />
    public IDatabase Database => Connection.GetDatabase();

    /// <inheritdoc />
    public event EventHandler Reconnected;

    private ConnectionMultiplexer Connection =>
        multiplexer ?? throw new InvalidOperationException("The Valkey connection is unavailable.");

    /// <inheritdoc />
    public string Key(string suffix) => $"{options.Value.KeyPrefix}:{suffix}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ConnectionMultiplexer client;
        try
        {
            ConfigurationOptions configuration = ConfigurationOptions.Parse(
                options.Value.ConnectionString
            );
            if (configuration.EndPoints.Count == 0)
                throw new ArgumentException("The connection string must specify a server.");

            // Keep the multiplexer alive if the first connection fails so it can reconnect.
            configuration.AbortOnConnectFail = false;
            client = await ConnectAsync(configuration, stoppingToken);
        }
        catch (Exception exception)
            when (exception
                    is ArgumentException
                        or FormatException
                        or OverflowException
                        or NotSupportedException
                        or RedisCommandException
            )
        {
            // The client validates the command map during connection, after parsing the options.
            // Either error can quote credentials, so keep the exception out of logs and /status.
            logger.LogWarning("The Valkey connection string is invalid. Valkey is unavailable.");
            return;
        }

        using ConnectionMultiplexer connection = client;
        connection.ConnectionRestored += OnConnectionRestored;
        multiplexer = connection;

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
        }
        finally
        {
            multiplexer = null;
            connection.ConnectionRestored -= OnConnectionRestored;
        }
    }

    private async Task<ConnectionMultiplexer> ConnectAsync(
        ConfigurationOptions configuration,
        CancellationToken stoppingToken
    )
    {
        while (true)
        {
            stoppingToken.ThrowIfCancellationRequested();

            try
            {
                return await ConnectionMultiplexer.ConnectAsync(configuration);
            }
            catch (Exception exception)
                when (exception is RedisConnectionException or SocketException or TimeoutException)
            {
                // If no multiplexer is created, there is no client to retry the connection.
                logger.LogWarning("The Valkey connection failed. Ninlil will retry in 5 seconds.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private void OnConnectionRestored(object sender, ConnectionFailedEventArgs args)
    {
        if (
            args.ConnectionType is ConnectionType.Interactive or ConnectionType.Subscription
            && IsConnected
        )
            Reconnected?.Invoke(this, EventArgs.Empty);
    }
}
