using Ninlil.Dhcp.Common.Enum;

// Define our namespace.
namespace Ninlil.Dhcp.Common.Statistics;

/// <summary>Counts DHCP traffic in fixed arrays so recording a packet needs no allocation.</summary>
public sealed class DhcpMessageCounters : IDhcpMessageCounters
{
    private readonly long[] v4Received = new long[256];
    private readonly long[] v4Sent = new long[256];
    private readonly long[] v4Relay = new long[3];
    private readonly long[] v6Received = new long[256];
    private readonly long[] v6Sent = new long[256];
    private readonly long[] v6Relay = new long[3];
    private long v4NoReply;
    private long v6NoReply;

    /// <inheritdoc />
    public void RecordV4(Dhcpv4MessageTypeEnum received, Dhcpv4MessageTypeEnum? sent)
    {
        Interlocked.Increment(ref v4Received[(byte)received]);
        if (sent.HasValue)
            Interlocked.Increment(ref v4Sent[(byte)sent.Value]);
        else
            Interlocked.Increment(ref v4NoReply);
    }

    /// <inheritdoc />
    public void RecordV4Relay(DhcpRelayCountEnum kind)
    {
        Interlocked.Increment(ref v4Relay[(int)kind]);
    }

    /// <inheritdoc />
    public void RecordV6(Dhcpv6MessageTypeEnum received, Dhcpv6MessageTypeEnum? sent)
    {
        Interlocked.Increment(ref v6Received[(byte)received]);
        if (sent.HasValue)
            Interlocked.Increment(ref v6Sent[(byte)sent.Value]);
        else
            Interlocked.Increment(ref v6NoReply);
    }

    /// <inheritdoc />
    public void RecordV6Relay(DhcpRelayCountEnum kind)
    {
        Interlocked.Increment(ref v6Relay[(int)kind]);
    }

    /// <inheritdoc />
    public DhcpMessageCountSnapshot Drain()
    {
        return new(
            Drain(v4Received),
            Drain(v4Sent),
            Drain(v4Relay),
            Drain(v6Received),
            Drain(v6Sent),
            Drain(v6Relay),
            Interlocked.Exchange(ref v4NoReply, 0),
            Interlocked.Exchange(ref v6NoReply, 0)
        );
    }

    private static long[] Drain(long[] counters)
    {
        long[] result = new long[counters.Length];
        for (int index = 0; index < counters.Length; index++)
            result[index] = Interlocked.Exchange(ref counters[index], 0);
        return result;
    }
}
