// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Entity;

/// <summary>
///     This class represents one client match rule of a <see cref="DnsClientGroupEntity" />. A
///     client matches by source address (<see cref="Cidr" />) or by a label carried in
///     a DoH path or a DoT or DoQ server name (<see cref="ClientId" />). Each row sets
///     exactly one of the two.
/// </summary>
public class DnsClientGroupNetworkEntity : EntityBase
{
    /// <summary>
    ///     This property contains the <see cref="DnsClientGroupEntity" /> this rule belongs to.
    /// </summary>
    public Guid ClientGroupId { get; set; }

    /// <summary>
    ///     This property contains the network, in CIDR notation (a bare IP address is a
    ///     <c>/32</c>/<c>/128</c> network of one address). <see langword="null" /> for a row that
    ///     instead matches by <see cref="ClientId" />.
    /// </summary>
    public string Cidr { get; set; }

    /// <summary>
    ///     The ClientID label to match case-insensitively, or <see langword="null" />
    ///     for a row that matches by <see cref="Cidr" />. A client can supply this label
    ///     without proving ownership of the name.
    /// </summary>
    public string ClientId { get; set; }
}
