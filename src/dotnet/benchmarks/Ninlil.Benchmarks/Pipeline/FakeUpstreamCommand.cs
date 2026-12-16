using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Define our namespace.
namespace Ninlil.Benchmarks.Pipeline;

/// <summary>
///     Hosts the synthetic DNS upstream as a standalone command for external benchmark clients.
///     The console host lifetime handles Ctrl+C and SIGTERM.
/// </summary>
internal static class FakeUpstreamCommand
{
    /// <summary>
    ///     Runs the UDP responder and reports its endpoint and count every ten seconds.
    ///     Returns two for invalid arguments and one when the socket cannot bind.
    /// </summary>
    public static async Task<int> RunAsync(string[] args)
    {
        IPEndPoint listenEndpoint = new(IPAddress.Any, 53);
        int delayMs = 0;
        for (int index = 0; index < args.Length; index += 2)
        {
            if (index + 1 == args.Length)
                return Usage();

            string value = args[index + 1];
            switch (args[index])
            {
                case "--listen" when TryParseListenEndpoint(value, out IPEndPoint endpoint):
                    listenEndpoint = endpoint;
                    break;
                case "--delay-ms" when int.TryParse(value, out int delay) && delay >= 0:
                    delayMs = delay;
                    break;
                default:
                    return Usage();
            }
        }

        try
        {
            await using FakeUpstreamDnsServer upstream = new(
                listenEndpoint,
                TimeSpan.FromMilliseconds(delayMs)
            );
            IPEndPoint boundEndpoint = new(listenEndpoint.Address, upstream.Port);

            HostApplicationBuilder builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            using IHost host = builder.Build();
            await host.StartAsync();
            CancellationToken stoppingToken = host
                .Services.GetRequiredService<IHostApplicationLifetime>()
                .ApplicationStopping;

            Report(boundEndpoint, upstream.ReceivedCount);
            using PeriodicTimer timer = new(TimeSpan.FromSeconds(10));
            try
            {
                while (await timer.WaitForNextTickAsync(stoppingToken))
                    Report(boundEndpoint, upstream.ReceivedCount);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // The console lifetime requests cancellation when the benchmark stops.
            }

            await host.StopAsync();
            return 0;
        }
        catch (SocketException exception)
        {
            Console.Error.WriteLine(
                $"Cannot listen on {listenEndpoint} (UDP). {exception.Message}"
            );
            return 1;
        }
    }

    private static bool TryParseListenEndpoint(string value, out IPEndPoint endpoint)
    {
        // TryParse accepts a bare IP address with port zero. The flag requires a port,
        // with brackets to distinguish IPv6 address separators from the port separator.
        int separator = value.LastIndexOf(':');
        if (
            separator > 0
            && (value[0] == '[' ? value[separator - 1] == ']' : value.IndexOf(':') == separator)
        )
            return IPEndPoint.TryParse(value, out endpoint);

        endpoint = null;
        return false;
    }

    private static void Report(IPEndPoint endpoint, long receivedCount) =>
        Console.WriteLine(
            $"Fake upstream listening on {endpoint} (UDP). Received queries: {receivedCount}"
        );

    private static int Usage()
    {
        Console.Error.WriteLine(
            "Usage: fake-upstream [--listen <address:port>] [--delay-ms <nonnegative integer>]"
        );
        return 2;
    }
}
