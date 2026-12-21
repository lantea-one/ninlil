using System.Net;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>An address and canonical name or alias from one hosts-file line.</summary>
/// <param name="Address">The address at the start of the line.</param>
/// <param name="Name">One DNS name that the address serves.</param>
public sealed record HostsFileEntry(IPAddress Address, DnsName Name)
{
    /// <summary>Indicates whether the text has no dot and can receive the expansion suffix.</summary>
    public bool IsBareName { get; init; } = Name.Labels.Count == 1;
}
