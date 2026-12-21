using Ninlil.Dns.Server.HostsFiles;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.HostsFiles;

/// <summary>Shows configured hosts-file settings in the API reference.</summary>
public sealed class HostsFilesSettingsDetailExample : IExamplesProvider<HostsFilesSettingsDetail>
{
    /// <inheritdoc />
    public HostsFilesSettingsDetail GetExamples() =>
        new(
            ["/etc/ninlil/hosts", "/etc/ninlil/hosts.d"],
            "lan.example",
            60,
            TimeSpan.FromSeconds(30)
        );
}

/// <summary>Shows a patch that replaces the hosts-file paths on this node.</summary>
public sealed class HostsFilesSettingsPatchRequestExample
    : IExamplesProvider<HostsFilesSettingsPatchRequest>
{
    /// <inheritdoc />
    public HostsFilesSettingsPatchRequest GetExamples() => new(Paths: ["/etc/ninlil/hosts.d"]);
}

/// <summary>Shows successful directory loading and a missing configured path in the API reference.</summary>
public sealed class HostsFilesStatusExample : IExamplesProvider<IReadOnlyList<HostsFileStatus>>
{
    /// <inheritdoc />
    public IReadOnlyList<HostsFileStatus> GetExamples() =>
        [
            new(
                "/etc/ninlil/hosts.d",
                "Directory",
                12,
                1,
                new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
                null
            ),
            new("/etc/ninlil/extra-hosts", "Missing", 0, 0, null, "Path does not exist."),
        ];
}
