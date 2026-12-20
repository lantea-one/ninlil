// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports the sampled active leases for one scope in a UTC bucket.</summary>
/// <param name="ScopeId">The scope identifier.</param>
/// <param name="ActiveLeases">The sampled active lease count.</param>
public sealed record DhcpScopeLeasePoint(Guid ScopeId, long ActiveLeases);
