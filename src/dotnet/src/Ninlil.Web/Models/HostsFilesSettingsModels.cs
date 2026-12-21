// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Hosts-file settings in effect on this node.</summary>
/// <param name="Paths">Absolute file or directory paths in the order used to choose PTR names.</param>
/// <param name="ExpandDomain">The suffix appended to single-label names. An empty string disables expansion.</param>
/// <param name="TimeToLiveSeconds">The lifetime of hosts-file DNS answers, in seconds.</param>
/// <param name="PollInterval">The time between checks for changes missed by file watchers.</param>
public sealed record HostsFilesSettingsDetail(
    IReadOnlyList<string> Paths,
    string ExpandDomain,
    uint TimeToLiveSeconds,
    TimeSpan PollInterval
);

/// <summary>A partial update to the hosts-file settings on this node. Omitted or null fields retain their values.</summary>
/// <param name="Paths">Up to 32 absolute paths in the order used to choose PTR names. An empty list clears the paths.</param>
/// <param name="ExpandDomain">The suffix to append to single-label names. Use an empty string to disable expansion.</param>
/// <param name="TimeToLiveSeconds">The lifetime of hosts-file DNS answers, from 1 to 86,400 seconds.</param>
/// <param name="PollInterval">The polling interval, from 1 second to 1 day.</param>
public sealed record HostsFilesSettingsPatchRequest(
    IReadOnlyList<string> Paths = null,
    string ExpandDomain = null,
    uint? TimeToLiveSeconds = null,
    TimeSpan? PollInterval = null
);
