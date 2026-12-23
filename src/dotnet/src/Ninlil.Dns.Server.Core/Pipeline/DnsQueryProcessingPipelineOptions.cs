// Define our namespace.
namespace Ninlil.Dns.Server.Core.Pipeline;

/// <summary>
///     Controls query handling through <c>DnsServer:Pipeline</c>. The pipeline settings
///     endpoint edits queue, concurrency and UDP limits. The probe presets control local
///     responses for Firefox and iCloud Private Relay. Probe policies and UDP limits apply
///     on reload. Worker count, concurrency and queue capacity apply on pipeline restart.
/// </summary>
public class DnsQueryProcessingPipelineOptions
{
    /// <summary>
    ///     This constant contains the configuration section name this class binds to.
    /// </summary>
    public const string SectionName = "DnsServer:Pipeline";

    /// <summary>
    ///     Answers the Firefox default DNS-over-HTTPS canary with NXDOMAIN when enabled.
    ///     The FirefoxCanary preset sets this independently of list filtering.
    /// </summary>
    public bool EnableFirefoxCanary { get; set; }

    /// <summary>
    ///     Answers the two iCloud Private Relay probe names with NXDOMAIN when enabled.
    ///     The DisablePrivateRelay preset leaves other iCloud names alone.
    /// </summary>
    public bool DisablePrivateRelay { get; set; }

    /// <summary>
    ///     This property contains how many tasks take queries off the queue. The default is one
    ///     per processor. A worker only starts a query and then reads the next one, so this does
    ///     not limit how many queries are in progress; <see cref="MaxConcurrentQueries" /> does.
    /// </summary>
    public int WorkerCount { get; set; } = Environment.ProcessorCount;

    /// <summary>
    ///     This property contains how many queries are answered at once, across all workers. A
    ///     slow query (a recursion that waits on a lame server, or a stream client that does not
    ///     read its reply) holds one slot instead of a whole worker, so it cannot stall other
    ///     clients. When every slot is busy the workers stop reading, the queue fills, and
    ///     transports wait to enqueue (the kernel drops UDP datagrams). The default, 1000,
    ///     is a bound on the memory that queries in progress hold, chosen to leave room for a
    ///     recursion that waits several seconds on an upstream server.
    /// </summary>
    public int MaxConcurrentQueries { get; set; } = 1000;

    /// <summary>
    ///     This property contains how many unprocessed queries may wait in the queue. When it is
    ///     full, transports wait to enqueue.
    /// </summary>
    public int ChannelCapacity { get; set; } = 4096;

    /// <summary>
    ///     This property contains the largest response, in octets, sent over UDP, whatever EDNS
    ///     payload size the client advertises. It prevents IP fragmentation from clients that
    ///     claim a very large buffer. The default, 1232, matches
    ///     <see cref="Resolution.DnsQueryDispatcher.DefaultUdpPayloadSizeOctets" />. It is also the
    ///     payload size advertised in OPT records the pipeline adds.
    /// </summary>
    public int MaxUdpPayloadSizeOctets { get; set; } = 1232;

    /// <summary>
    ///     This property contains the largest multiple of a UDP query's size that its response may
    ///     be. It limits reflection attacks, where a small spoofed query makes this server send a
    ///     large response to a forged address. The cap is never below
    ///     <see cref="MinUdpAmplificationFloorSizeOctets" />. With the default of 20, a typical
    ///     40 to 70 octet EDNS query still allows an 800 to 1400 octet answer.
    /// </summary>
    public double MaxUdpAmplificationFactor { get; set; } = 20;

    /// <summary>
    ///     This property contains the lowest value the <see cref="MaxUdpAmplificationFactor" />
    ///     cap can drop to, so a very small query is not limited to an unusably small response.
    ///     The default, 512 octets, is the RFC 1035 UDP limit every client supports.
    /// </summary>
    public int MinUdpAmplificationFloorSizeOctets { get; set; } = 512;
}
