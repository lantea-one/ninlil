// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>Supplies one consistent snapshot for the lifetime of a hosts-file lookup.</summary>
public interface IHostsFileTableProvider
{
    /// <summary>The latest table published by the file loader.</summary>
    HostsFileTable Current { get; }
}
