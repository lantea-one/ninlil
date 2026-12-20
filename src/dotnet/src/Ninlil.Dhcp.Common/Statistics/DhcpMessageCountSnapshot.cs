using Ninlil.Dhcp.Common.Enum;

// Define our namespace.
namespace Ninlil.Dhcp.Common.Statistics;

/// <summary>Holds counts since the preceding statistics flush, indexed by message type or relay outcome.</summary>
public sealed record DhcpMessageCountSnapshot(
    IReadOnlyList<long> V4Received,
    IReadOnlyList<long> V4Sent,
    IReadOnlyList<long> V4Relay,
    IReadOnlyList<long> V6Received,
    IReadOnlyList<long> V6Sent,
    IReadOnlyList<long> V6Relay,
    long V4NoReply,
    long V6NoReply
);
