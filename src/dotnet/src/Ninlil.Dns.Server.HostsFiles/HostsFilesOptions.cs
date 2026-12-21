// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>Controls the node-local files that supply forward and reverse DNS answers.</summary>
public sealed class HostsFilesOptions
{
    /// <summary>Configuration section read by the hosts-file loader.</summary>
    public const string SectionName = "DnsServer:HostsFiles";

    /// <summary>Ordered files and directories. The system hosts file is never added implicitly.</summary>
    public List<string> Paths { get; set; } = [];

    /// <summary>Optional suffix for bare names in the files, independent of the local-domain fallback.</summary>
    public string ExpandDomain { get; set; } = "";

    /// <summary>Lifetime of positive records in a downstream cache.</summary>
    public uint TimeToLiveSeconds { get; set; } = 60;

    /// <summary>How often to check size and modification time even if no watcher events arrive.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Whether the value disables expansion or supplies a valid host-name suffix.</summary>
    public static bool IsValidDomain(string domain) =>
        domain == "" || HostsFileParser.IsValidName(domain);
}
