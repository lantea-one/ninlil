using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>
/// Loads the initial table before serving queries, then serializes polls, file notifications
/// and configuration changes. DNS readers never wait for disk or for another lookup.
/// </summary>
public sealed class HostsFileLoader(
    IOptionsMonitor<HostsFilesOptions> options,
    ILogger<HostsFileLoader> logger
) : BackgroundService, IHostsFileTableProvider, IHostsFileStatusProvider
{
    /// <summary>Answers and diagnostics from the same complete load.</summary>
    private sealed record Snapshot(
        HostsFileTable Table,
        IReadOnlyList<HostsFileStatus> Status,
        string Domain
    );

    private readonly HostsFileReader reader = new();
    private readonly SemaphoreSlim reload = new(1, 1);
    private readonly SemaphoreSlim signal = new(0, 1);
    private readonly List<FileSystemWatcher> watchers = [];
    private volatile Snapshot snapshot = new(HostsFileTable.Create([]), [], "");
    private TimeSpan interval = TimeSpan.FromSeconds(30);
    private IDisposable subscription;

    /// <inheritdoc/>
    public HostsFileTable Current => snapshot.Table;

    /// <inheritdoc/>
    public IReadOnlyList<HostsFileStatus> Status => snapshot.Status;

    /// <inheritdoc/>
    public override async Task StartAsync(CancellationToken stoppingToken)
    {
        subscription = options.OnChange(_ => Wake());
        await ReloadAsync(stoppingToken);
        await base.StartAsync(stoppingToken);
    }

    /// <summary>Refreshes the whole snapshot, including changes invisible to timestamp polling.</summary>
    public Task ReloadAsync(CancellationToken stoppingToken = default) =>
        RefreshAsync(true, stoppingToken);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            bool notified = await signal.WaitAsync(interval, stoppingToken);
            if (notified)
            {
                // One save often creates multiple events or renames a temporary file.
                await Task.Delay(75, stoppingToken);
                signal.Wait(0);
            }
            try
            {
                await RefreshAsync(notified, stoppingToken);
            }
            catch (OptionsValidationException)
            {
                logger.LogWarning(
                    "Invalid hosts-file settings. Keeping the last valid configuration."
                );
            }
        }
    }

    private async Task RefreshAsync(bool force, CancellationToken stoppingToken)
    {
        await reload.WaitAsync(stoppingToken);
        try
        {
            HostsFilesOptions settings = options.CurrentValue;
            Snapshot old = snapshot;
            var result = await reader.ReadAsync(settings.Paths, force, stoppingToken);
            bool reconfigure = !old
                .Status.Select(row => (row.Path, row.Kind))
                .SequenceEqual(result.Status.Select(row => (row.Path, row.Kind)));
            if (reconfigure)
                Watch(result.Status);
            interval = settings.PollInterval;
            HostsFileTable table =
                result.Changed
                || old.Domain != settings.ExpandDomain
                || old.Table.TimeToLiveSeconds != settings.TimeToLiveSeconds
                    ? HostsFileTable.Create(
                        result.Entries,
                        settings.ExpandDomain,
                        settings.TimeToLiveSeconds
                    )
                    : old.Table;
            snapshot = new(table, Array.AsReadOnly(result.Status), settings.ExpandDomain);
            if (table.Limited && !old.Table.Limited)
                logger.LogWarning(
                    "A hosts name exceeds the DNS answer limit. Serving only the first 4000 IPv4 and 2048 IPv6 addresses per name."
                );
            foreach (HostsFileStatus row in result.Status)
                if (
                    row.LastError is not null
                    && !old.Status.Any(s => s.Path == row.Path && s.LastError == row.LastError)
                )
                    logger.LogWarning("Hosts path {Path}: {Error}", row.Path, row.LastError);
        }
        finally
        {
            reload.Release();
        }
    }

    private void Wake()
    {
        lock (signal)
            if (signal.CurrentCount == 0)
                signal.Release();
    }

    private void Watch(IEnumerable<HostsFileStatus> paths)
    {
        foreach (var watcher in watchers)
            watcher.Dispose();
        watchers.Clear();
        foreach (var row in paths)
        {
            bool directory = row.Kind == "Directory";
            string parent = directory ? row.Path : Path.GetDirectoryName(row.Path);
            if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
                continue;
            try
            {
                var watcher = new FileSystemWatcher(
                    parent,
                    directory ? "*" : Path.GetFileName(row.Path)
                );
                watchers.Add(watcher);
                watcher.Changed += OnChange;
                watcher.Created += OnChange;
                watcher.Deleted += OnChange;
                watcher.Renamed += OnChange;
                watcher.Error += (_, _) => Wake();
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
                when (ex
                        is IOException
                            or UnauthorizedAccessException
                            or ArgumentException
                            or NotSupportedException
                )
            {
                logger.LogWarning(
                    "Cannot watch hosts path {Path}. Polling remains active.",
                    row.Path
                );
            }
        }
    }

    private void OnChange(object sender, FileSystemEventArgs args) => Wake();

    /// <inheritdoc/>
    public override void Dispose()
    {
        subscription?.Dispose();
        foreach (var watcher in watchers)
            watcher.Dispose();
        base.Dispose();
    }
}
