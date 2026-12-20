// Define our namespace.
namespace Ninlil.Dns.Server.Statistics;

/// <summary>
///     Supplies the persistent node identity used to attribute rollups to the host that writes them.
/// </summary>
public interface IStatisticsNodeIdentity
{
    /// <summary>
    ///     Gets the node identifier shared with the cluster configuration.
    /// </summary>
    Guid NodeId { get; }
}

/// <summary>
///     Carries the composition root's stable node identifier into the statistics project.
/// </summary>
public sealed class StatisticsNodeIdentity(Guid nodeId) : IStatisticsNodeIdentity
{
    /// <inheritdoc />
    public Guid NodeId { get; } = nodeId;
}
