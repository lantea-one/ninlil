using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.Core.Hygiene;

/// <summary>Builds zone lookup keys for single-label name sources without parsing display text.</summary>
public static class LocalHostNameLookup
{
    /// <summary>
    ///     Appends the domain to one label. A name that would exceed the DNS wire limit
    ///     cannot be registered in this zone, so the caller can try the next source.
    /// </summary>
    public static DnsName Qualify(DnsName name, DnsName domain) =>
        name.Labels.Count == 1
        && name.WireLength + domain.WireLength - 1 <= DnsName.MaximumWireLength
            ? new DnsName([.. name.Labels, .. domain.Labels])
            : null;
}
