using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.HostsFiles;
using Ninlil.Dns.Server.Presets;
using Ninlil.Web.Examples.HostsFiles;
using Ninlil.Web.Examples.Settings;
using Ninlil.Web.Models;
using Ninlil.Web.Options;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>Reads and updates the hosts-file configuration and reports the loader's status on this node.</summary>
/// <param name="hostsFilesOptions">The live hosts-file configuration.</param>
/// <param name="statusProvider">The loader's most recent status for each configured path.</param>
/// <param name="loader">Refreshes status after the configuration watcher observes new paths.</param>
/// <param name="runtimeConfigurationOptions">The file where changes are saved.</param>
[ApiController]
[Route("api/hosts-files-settings")]
public sealed class HostsFilesSettingsController(
    IOptionsMonitor<HostsFilesOptions> hostsFilesOptions,
    IHostsFileStatusProvider statusProvider,
    HostsFileLoader loader,
    RuntimeConfigurationOptions runtimeConfigurationOptions
) : ControllerBase
{
    /// <summary>Returns the current settings. Requires <c>hostsfilessettings:read</c>.</summary>
    [HttpGet]
    [RequirePermission("hostsfilessettings:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(HostsFilesSettingsDetailExample))]
    public ActionResult<HostsFilesSettingsDetail> Get()
    {
        HostsFilesOptions current = hostsFilesOptions.CurrentValue;
        return Ok(
            new HostsFilesSettingsDetail(
                current.Paths,
                current.ExpandDomain,
                current.TimeToLiveSeconds,
                current.PollInterval
            )
        );
    }

    /// <summary>Returns the loader's last result for each configured path. Requires <c>hostsfilessettings:read</c>.</summary>
    [HttpGet("status")]
    [RequirePermission("hostsfilessettings:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(HostsFilesStatusExample))]
    public ActionResult<IReadOnlyList<HostsFileStatus>> GetStatus() => Ok(statusProvider.Status);

    /// <summary>
    ///     Updates the settings on this node. The watcher applies them without a restart.
    ///     Paths refer to this server's filesystem, so the write never propagates to cluster peers.
    ///     Requires <c>hostsfilessettings:write</c>.
    /// </summary>
    [HttpPatch]
    [RequirePermission("hostsfilessettings:write")]
    [SwaggerRequestExample(
        typeof(HostsFilesSettingsPatchRequest),
        typeof(HostsFilesSettingsPatchRequestExample)
    )]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(RuntimeSettingsWriteResultExample))]
    [ProducesResponseType<RuntimeSettingsWriteResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<RuntimeSettingsWriteResult>> Patch(
        [FromBody] HostsFilesSettingsPatchRequest patch,
        CancellationToken stoppingToken
    )
    {
        List<PresetConfigurationSetting> settings = [];
        if (patch.Paths is { } paths)
        {
            if (paths.Count > 32 || paths.Any(path => !IsAbsolutePath(path)))
                throw new ValidationException(
                    "'paths' must contain at most 32 fully qualified paths."
                );

            settings.Add(
                new(HostsFilesOptions.SectionName, nameof(HostsFilesOptions.Paths), paths)
            );
        }

        if (patch.ExpandDomain is { } domain)
        {
            if (!HostsFilesOptions.IsValidDomain(domain))
                throw new ValidationException(
                    "'expandDomain' must be a valid domain or an empty string."
                );

            settings.Add(
                new(HostsFilesOptions.SectionName, nameof(HostsFilesOptions.ExpandDomain), domain)
            );
        }

        if (patch.TimeToLiveSeconds is { } ttl)
        {
            if (ttl is < 1 or > 86_400)
                throw new ValidationException(
                    "'timeToLiveSeconds' must be from 1 to 86400 seconds."
                );

            settings.Add(
                new(HostsFilesOptions.SectionName, nameof(HostsFilesOptions.TimeToLiveSeconds), ttl)
            );
        }

        if (patch.PollInterval is { } interval)
        {
            if (interval < TimeSpan.FromSeconds(1) || interval > TimeSpan.FromDays(1))
                throw new ValidationException("'pollInterval' must be from 1 second to 1 day.");

            settings.Add(
                new(
                    HostsFilesOptions.SectionName,
                    nameof(HostsFilesOptions.PollInterval),
                    interval.ToString("c")
                )
            );
        }

        if (settings.Count == 0)
            return Ok(new RuntimeSettingsWriteResult("Nothing to change. The patch was empty."));

        bool pathsChanged =
            patch.Paths is { } newPaths
            && !hostsFilesOptions.CurrentValue.Paths.SequenceEqual(newPaths);
        await PresetConfigurationFileApplier.ApplyAsync(
            settings,
            runtimeConfigurationOptions.ConfigurationFilePath
        );

        string note = RuntimeSettingsWriteResult.HotReloadedNote;
        if (pathsChanged && !await TryRefreshStatusAsync(patch.Paths, stoppingToken))
            note = "Saved. Hosts-file reload is pending and requires no restart.";

        return Ok(new RuntimeSettingsWriteResult(note));
    }

    // An atomic save returns before the JSON watcher reloads the options. Give the
    // loader time to read the new paths so the console can request the updated status.
    private async Task<bool> TryRefreshStatusAsync(
        IReadOnlyList<string> paths,
        CancellationToken stoppingToken
    )
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken
        );
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        TaskCompletionSource reloaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

        bool OptionsMatch(HostsFilesOptions options) => options.Paths.SequenceEqual(paths);

        using IDisposable subscription = hostsFilesOptions.OnChange(options =>
        {
            if (OptionsMatch(options))
                reloaded.TrySetResult();
        });

        try
        {
            if (!OptionsMatch(hostsFilesOptions.CurrentValue))
                await reloaded.Task.WaitAsync(timeout.Token);

            if (!statusProvider.Status.Select(status => status.Path).SequenceEqual(paths))
                await loader.ReloadAsync(timeout.Token);

            return statusProvider.Status.Select(status => status.Path).SequenceEqual(paths);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private static bool IsAbsolutePath(string path) =>
        !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path)
        && path.IndexOfAny(Path.GetInvalidPathChars()) < 0;
}
