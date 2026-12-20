// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Names one node with recorded statistics.</summary>
/// <param name="NodeId">The stable node identifier.</param>
/// <param name="Name">The registered name, local label or identifier.</param>
/// <param name="IsThisNode">Whether this is the responding node.</param>
public sealed record StatisticsNode(Guid NodeId, string Name, bool IsThisNode);
