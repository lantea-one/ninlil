using System.ComponentModel;
using System.Net;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Define our namespace.
namespace Ninlil.Dns.Server.Nftables;

/// <summary>
///     A single worker owns the native calls. Slow netlink replies cannot stall the
///     shared event dispatcher or build an unbounded backlog of address updates.
/// </summary>
internal sealed class NftablesWriter(ILogger<NftablesWriter> logger)
    : BackgroundService,
        INftablesSetWriter
{
    private readonly Channel<(NftablesTarget Target, IPAddress Address)> pending =
        Channel.CreateBounded<(NftablesTarget, IPAddress)>(
            new BoundedChannelOptions(1024) { SingleReader = true }
        );

    private long lastDropWarning;
    private long lastWriteWarning;

    /// <inheritdoc />
    public void Add(NftablesTarget target, IPAddress address)
    {
        if (!pending.Writer.TryWrite((target, address)) && ShouldWarn(ref lastDropWarning))
            logger.LogWarning(
                "The nftables queue is full. Dropping address updates until space is available."
            );
    }

    /// <summary>One unavailable set must not prevent updates to other sets.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (target, address) in pending.Reader.ReadAllAsync(stoppingToken))
        {
            if (stoppingToken.IsCancellationRequested)
                break;
            try
            {
                NftablesNetlink.Add(target, address);
            }
            catch (Exception exception)
                when (exception
                        is Win32Exception
                            or IOException
                            or DllNotFoundException
                            or EntryPointNotFoundException
                )
            {
                if (ShouldWarn(ref lastWriteWarning))
                    logger.LogWarning(
                        exception,
                        "Cannot add an address to nftables set {Family} {Table} {Set}. Check the set type, namespace and CAP_NET_ADMIN.",
                        target.Family,
                        target.Table,
                        target.Set
                    );
            }
        }
    }

    private static bool ShouldWarn(ref long last)
    {
        long now = Environment.TickCount64;
        if (last != 0 && now - last < 60_000)
            return false;
        last = now;
        return true;
    }
}
