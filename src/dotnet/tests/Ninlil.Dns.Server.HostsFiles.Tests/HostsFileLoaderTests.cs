using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles.Tests;

/// <summary>Exercises reloads with temporary files, a live options monitor and the hosted polling loop.</summary>
public sealed class HostsFileLoaderTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("ninlil-hosts-").FullName;
    private readonly Monitor monitor = new();
    private readonly DnsName printer = DnsName.Parse("printer");

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(root, true);

    /// <summary>An unconfigured node never publishes the machine's names.</summary>
    [Fact]
    public async Task Reload_WithDefaults_LoadsNothing()
    {
        using var loader = Create();
        await loader.ReloadAsync();
        Assert.Empty(monitor.CurrentValue.Paths);
        Assert.Empty(loader.Status);
        Assert.Empty(loader.Current.GetAddresses(DnsName.Parse("localhost")));
        Assert.Equal(60u, loader.Current.TimeToLiveSeconds);
        Assert.Equal(TimeSpan.FromSeconds(30), monitor.CurrentValue.PollInterval);
    }

    /// <summary>Files in a directory use ordinal name order and do not include subdirectories.</summary>
    [Fact]
    public async Task Reload_WithDirectoryAndFile_PreservesFirstNameAndAllAddresses()
    {
        string dir = Directory.CreateDirectory(Path.Combine(root, "list")).FullName;
        string nested = Directory.CreateDirectory(Path.Combine(dir, "nested")).FullName;
        string later = Path.Combine(root, "other");
        string first = Path.Combine(dir, "a");
        await File.WriteAllTextAsync(Path.Combine(dir, "b"), "192.0.2.1 second printer");
        await File.WriteAllTextAsync(first, "192.0.2.1 first printer\ninvalid line");
        await File.WriteAllTextAsync(Path.Combine(nested, "ignore"), "192.0.2.7 printer");
        await File.WriteAllTextAsync(later, "192.0.2.2 printer");
        if (!OperatingSystem.IsWindows())
            File.CreateSymbolicLink(Path.Combine(dir, "link"), later);

        using var loader = Create(dir, later);
        monitor.CurrentValue.ExpandDomain = "lan";
        await loader.ReloadAsync();
        var old = loader.Current;
        Assert.Equal("Directory", loader.Status[0].Kind);
        Assert.Equal(4, loader.Status[0].EntriesLoaded);
        Assert.Equal(1, loader.Status[0].InvalidLines);
        Assert.Equal(DnsName.Parse("first.lan"), old.GetFirstName(IPAddress.Parse("192.0.2.1")));
        Assert.Equal(
            new[] { "192.0.2.1", "192.0.2.2" },
            old.GetAddresses(DnsName.Parse("printer.lan")).Select(ip => ip.ToString())
        );
        File.Delete(first);
        await loader.ReloadAsync();
        Assert.Equal(
            DnsName.Parse("second.lan"),
            loader.Current.GetFirstName(IPAddress.Parse("192.0.2.1"))
        );
        Assert.Equal(DnsName.Parse("first.lan"), old.GetFirstName(IPAddress.Parse("192.0.2.1")));
    }

    /// <summary>Failed reads retain data until the next good read or explicit removal.</summary>
    [Fact]
    public async Task Reload_WhenAFileGoesMissingOrExceedsTheLimit_RetainsItsLastGoodNames()
    {
        string path = Path.Combine(root, "hosts");
        await File.WriteAllTextAsync(path, "192.0.2.3 printer");
        using var loader = Create(path);
        await loader.ReloadAsync();
        var good = Assert.Single(loader.Status);
        Assert.NotNull(good.LastLoadUtc);
        File.Delete(path);
        await loader.ReloadAsync();
        Assert.Equal("Missing", Assert.Single(loader.Status).Kind);
        Assert.NotNull(loader.Status[0].LastError);
        Assert.Equal(good.LastLoadUtc, loader.Status[0].LastLoadUtc);
        Assert.Single(loader.Current.GetAddresses(printer));
        using (var file = File.Create(path))
            file.SetLength(16 * 1024 * 1024 + 1);
        await loader.ReloadAsync();
        Assert.Contains("16 MiB", loader.Status[0].LastError);
        Assert.Equal(
            IPAddress.Parse("192.0.2.3"),
            Assert.Single(loader.Current.GetAddresses(printer))
        );
        await File.WriteAllTextAsync(path, "192.0.2.4 printer");
        await loader.ReloadAsync();
        Assert.Null(loader.Status[0].LastError);
        Assert.Equal(
            IPAddress.Parse("192.0.2.4"),
            Assert.Single(loader.Current.GetAddresses(printer))
        );
        monitor.CurrentValue.Paths.Clear();
        await loader.ReloadAsync();
        Assert.Empty(loader.Current.GetAddresses(printer));
    }

    /// <summary>The initial parent is absent, so no watcher can announce its file to the polling loop.</summary>
    [Fact]
    public async Task Start_WhenAnUnwatchedFileAppears_PollsAndReloadsTheFile()
    {
        string parent = Path.Combine(root, "pending");
        string path = Path.Combine(parent, "hosts");
        using var loader = Create(path);
        monitor.CurrentValue.PollInterval = TimeSpan.FromMilliseconds(100);
        await loader.StartAsync(CancellationToken.None);
        try
        {
            Assert.Equal("Missing", Assert.Single(loader.Status).Kind);
            Directory.CreateDirectory(parent);
            await File.WriteAllTextAsync(path, "192.0.2.1 printer");
            await UntilAsync(() => loader.Current.GetAddresses(printer).Count == 1);
            await File.WriteAllTextAsync(path, "192.0.2.20 printer");
            await UntilAsync(() =>
                loader.Current.GetAddresses(printer).Contains(IPAddress.Parse("192.0.2.20"))
            );
        }
        finally
        {
            await loader.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>With a long poll interval, only the options subscription and watcher can wake the loader in time.</summary>
    [Fact]
    public async Task Start_WhenOptionsAndAFileChange_UpdatesBeforeTheNextPoll()
    {
        string path = Path.Combine(root, "hosts");
        await File.WriteAllTextAsync(path, "192.0.2.1 printer");
        using var loader = Create();
        await loader.StartAsync(CancellationToken.None);
        try
        {
            monitor.Publish(new() { Paths = [path], TimeToLiveSeconds = 12 });
            await UntilAsync(() => loader.Current.TimeToLiveSeconds == 12);
            Assert.Single(loader.Current.GetAddresses(printer));
            string replacement = Path.Combine(root, "new");
            await File.WriteAllTextAsync(replacement, "192.0.2.2 printer");
            File.Move(replacement, path, true);
            await UntilAsync(() =>
                loader.Current.GetAddresses(printer).Contains(IPAddress.Parse("192.0.2.2"))
            );
            monitor.Publish(new());
            await UntilAsync(() => loader.Current.GetAddresses(printer).Count == 0);
        }
        finally
        {
            await loader.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>An unreadable directory member must not discard its old names or hide a sibling update.</summary>
    [Fact]
    public async Task Reload_WithAnUnreadableMember_KeepsOnlyThatFilesLastGoodEntries()
    {
        string first = Path.Combine(root, "a");
        string second = Path.Combine(root, "b");
        await File.WriteAllTextAsync(first, "192.0.2.1 printer");
        await File.WriteAllTextAsync(second, "192.0.2.2 printer");
        using var loader = Create(root);
        await loader.ReloadAsync();
        // Invalid UTF-8 makes the file unreadable even when the test runs as root.
        await File.WriteAllBytesAsync(first, [0x80, 0x81]);
        await File.WriteAllTextAsync(second, "192.0.2.3 printer");
        await loader.ReloadAsync();
        Assert.NotNull(Assert.Single(loader.Status).LastError);
        Assert.Equal(
            new[] { "192.0.2.1", "192.0.2.3" },
            loader.Current.GetAddresses(printer).Select(ip => ip.ToString())
        );
        await File.WriteAllTextAsync(first, "");
        await loader.ReloadAsync();
        Assert.Null(loader.Status[0].LastError);
        Assert.Equal(
            IPAddress.Parse("192.0.2.3"),
            Assert.Single(loader.Current.GetAddresses(printer))
        );
    }

    /// <summary>A partial directory listing cannot establish PTR order. Keep the last complete generation.</summary>
    [Fact]
    public async Task Reload_WhenADirectoryExceedsTheFileLimit_PreservesPreviousEntries()
    {
        await File.WriteAllTextAsync(Path.Combine(root, "hosts"), "192.0.2.1 printer");
        using var loader = Create(root);
        await loader.ReloadAsync();
        for (int i = 0; i < 4096; i++)
            File.Create(Path.Combine(root, i.ToString())).Dispose();
        await loader.ReloadAsync();
        Assert.Contains("count limit", Assert.Single(loader.Status).LastError);
        Assert.Single(loader.Current.GetAddresses(printer));
    }

    private HostsFileLoader Create(params string[] paths)
    {
        monitor.CurrentValue.Paths.AddRange(paths);
        return new(monitor, NullLogger<HostsFileLoader>.Instance);
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!ready())
            await Task.Delay(20, deadline.Token);
    }

    /// <summary>Publishes test settings independently of the underlying file notifications.</summary>
    private sealed class Monitor : IOptionsMonitor<HostsFilesOptions>
    {
        private Action<HostsFilesOptions, string> callback;

        /// <inheritdoc/>
        public HostsFilesOptions CurrentValue { get; private set; } = new();

        /// <inheritdoc/>
        public HostsFilesOptions Get(string name) => CurrentValue;

        /// <inheritdoc/>
        public IDisposable OnChange(Action<HostsFilesOptions, string> listener)
        {
            callback = listener;
            return null;
        }

        /// <summary>Simulates a settings-file reload.</summary>
        public void Publish(HostsFilesOptions value)
        {
            CurrentValue = value;
            callback?.Invoke(value, "");
        }
    }
}
