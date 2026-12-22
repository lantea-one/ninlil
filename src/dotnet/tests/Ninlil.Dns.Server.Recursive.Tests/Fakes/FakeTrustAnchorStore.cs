using Ninlil.Dns.Server.Recursive.Validation;

namespace Ninlil.Dns.Server.Recursive.Tests.Fakes;

/// <summary>
///     This class is an in-memory trust anchor store with a fixed set of anchors, so a test
///     controls which root key DnssecValidator trusts without touching disk.
/// </summary>
public sealed class FakeTrustAnchorStore(IReadOnlyList<TrustAnchor> anchors) : ITrustAnchorStore
{
    /// <summary>Returns the configured anchors that the validator may start from.</summary>
    public IReadOnlyList<TrustAnchor> GetValidAnchors() => anchors;

    /// <summary>Reports no persistent rollover history for the fixed-anchor fixture.</summary>
    public IReadOnlyList<PersistedTrustAnchor> GetAll() => [];

    /// <summary>Ignores saves because these fixtures use fixed validation anchors.</summary>
    public void Save(IReadOnlyList<PersistedTrustAnchor> anchors) { }
}
