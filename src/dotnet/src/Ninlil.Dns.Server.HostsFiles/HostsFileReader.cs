using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>
/// Reads one generation of the configured paths. An unchanged file reuses its parsed
/// entries. A failed read keeps the file's previous data and retries on the next poll.
/// </summary>
internal sealed partial class HostsFileReader
{
    internal const int MaximumBytes = 16 * 1024 * 1024;
    internal const int MaximumEntries = 1_000_000;
    internal const int MaximumFiles = 4096;
    private const string TooManyFiles = "The hosts file count limit was reached.";
    private const string TooManyEntries = "The hosts entry limit was reached.";
    private const string Unreadable = "Cannot read this path or a file in this directory.";

    /// <summary>One successful parse and the metadata used for polling.</summary>
    private sealed record LoadedFile(
        long Size,
        DateTime Modified,
        DateTimeOffset Loaded,
        HostsFileParseResult Data,
        bool Retry = false
    );

    /// <summary>A path's last readable members, including individual files retained on error.</summary>
    private sealed record PathData(HostsFileStatus Status, Dictionary<string, LoadedFile> Files);

    private Dictionary<string, PathData> previous = [];
    private List<LoadedFile> ordered = [];

    /// <summary>Builds status and a stable sequence in configured order, sharing unchanged file data.</summary>
    internal async Task<(
        HostsFileStatus[] Status,
        IEnumerable<HostsFileEntry> Entries,
        bool Changed
    )> ReadAsync(IReadOnlyList<string> paths, bool force, CancellationToken stoppingToken)
    {
        Dictionary<string, PathData> next = [];
        List<LoadedFile> files = [];
        List<HostsFileStatus> statuses = [];
        int remaining = MaximumEntries;
        foreach (string path in paths)
        {
            stoppingToken.ThrowIfCancellationRequested();
            previous.TryGetValue(path, out PathData prior);
            Dictionary<string, LoadedFile> members = [];
            string kind = "Missing";
            string error = null;
            int before = remaining;
            long invalid = 0;
            DateTimeOffset? last = null;

            void Include(string name, LoadedFile file)
            {
                if (files.Count >= MaximumFiles)
                {
                    error = TooManyFiles;
                    return;
                }
                if (file.Data.Entries.Count > remaining)
                {
                    error = TooManyEntries;
                    return;
                }
                members[name] = file;
                files.Add(file);
                remaining -= file.Data.Entries.Count;
                invalid += file.Data.InvalidLines;
                if (last is null || file.Loaded > last)
                    last = file.Loaded;
                if (file.Data.Truncated)
                    error = TooManyEntries;
            }

            try
            {
                var attributes = File.GetAttributes(path);
                bool directory = attributes.HasFlag(FileAttributes.Directory);
                kind = directory ? "Directory" : "File";
                int slots = MaximumFiles - files.Count;
                // Bound enumeration before sorting so even a directory of empty files
                // cannot exhaust memory. A truncated directory has no stable first name.
                string[] names = directory
                    ? Directory
                        .EnumerateFiles(
                            path,
                            "*",
                            new EnumerationOptions
                            {
                                AttributesToSkip =
                                    FileAttributes.ReparsePoint | FileAttributes.Device,
                                IgnoreInaccessible = false,
                            }
                        )
                        .Take(slots + 1)
                        .Order(StringComparer.Ordinal)
                        .ToArray()
                    : [path];
                if (names.Length > slots)
                {
                    error = TooManyFiles;
                    if (prior is not null)
                        foreach (var pair in prior.Files)
                            Include(pair.Key, pair.Value);
                }
                else
                    foreach (string name in names)
                    {
                        stoppingToken.ThrowIfCancellationRequested();
                        if (remaining == 0)
                        {
                            error = TooManyEntries;
                            break;
                        }
                        LoadedFile old = prior?.Files.GetValueOrDefault(name);
                        try
                        {
                            FileInfo info = new(name);
                            if (info.Length > MaximumBytes)
                                error = "A hosts file exceeds the 16 MiB size limit.";
                            else
                            {
                                LoadedFile file =
                                    !force
                                    && old is { Retry: false, Data.Truncated: false }
                                    && old.Size == info.Length
                                    && old.Modified == info.LastWriteTimeUtc
                                    && old.Data.Entries.Count <= remaining
                                        ? old
                                        : await ReadFileAsync(
                                            info,
                                            remaining,
                                            directory,
                                            stoppingToken
                                        );
                                Include(name, file);
                                continue;
                            }
                        }
                        catch (Exception ex) when (IsFileError(ex))
                        {
                            error = Unreadable;
                        }
                        if (old is not null)
                            Include(name, old.Retry ? old : old with { Retry = true });
                    }
                if (names.Length == 0)
                    last = prior is { Files.Count: 0, Status.LastError: null }
                        ? prior.Status.LastLoadUtc
                        : DateTimeOffset.UtcNow;
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                error = ex is FileNotFoundException or DirectoryNotFoundException
                    ? "Path not found."
                    : Unreadable;
                if (prior is not null)
                    foreach (var pair in prior.Files)
                        Include(pair.Key, pair.Value);
            }

            HostsFileStatus status = new(
                path,
                kind,
                before - remaining,
                (int)Math.Min(invalid, int.MaxValue),
                last,
                error
            );
            next[path] = new(status, members);
            statuses.Add(status);
        }

        bool changed = !ordered.SequenceEqual(files, ReferenceEqualityComparer.Instance);
        ordered = files;
        previous = next;
        return (statuses.ToArray(), files.SelectMany(file => file.Data.Entries), changed);
    }

    private static bool IsFileError(Exception ex) =>
        ex
            is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or ArgumentException;

    // A directory can contain FIFOs. A normal blocking open waits for a writer
    // before a FileStream can even check whether the descriptor is seekable.
    [LibraryImport(
        "libc",
        EntryPoint = "open",
        StringMarshalling = StringMarshalling.Utf8,
        SetLastError = true
    )]
    private static partial SafeFileHandle OpenUnix(string path, int flags);

    private static FileStream OpenFile(string name, bool directoryMember)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return new FileStream(
                name,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            );

        // O_RDONLY | O_NONBLOCK | O_CLOEXEC, plus O_NOFOLLOW for directory members.
        // Explicitly named files may be links to the operator's system hosts file.
        int flags = OperatingSystem.IsMacOS() ? 0x01000004 : 0x80800;
        if (directoryMember)
        {
            // Linux ARM swaps the O_NOFOLLOW and O_LARGEFILE bits relative to x86.
            bool arm =
                RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64;
            flags |=
                OperatingSystem.IsMacOS() ? 0x0100
                : arm ? 0x8000
                : 0x20000;
        }
        SafeFileHandle handle = OpenUnix(name, flags);
        try
        {
            if (handle.IsInvalid)
                throw new IOException();
            return new FileStream(handle, FileAccess.Read);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static async Task<LoadedFile> ReadFileAsync(
        FileInfo info,
        int remaining,
        bool directoryMember,
        CancellationToken stoppingToken
    )
    {
        long length = info.Length;
        DateTime modified = info.LastWriteTimeUtc;
        // A growing file must not bypass the size check. A short or changing
        // read leaves the prior data in service until the next reload.
        await using var stream = OpenFile(info.FullName, directoryMember);
        if (!stream.CanSeek || stream.Length != length)
            throw new IOException();
        byte[] buffer = new byte[length];
        await stream.ReadExactlyAsync(buffer, stoppingToken);
        info.Refresh();
        if (info.Length != length || info.LastWriteTimeUtc != modified)
            throw new IOException();
        using var text = new StreamReader(new MemoryStream(buffer), new UTF8Encoding(false, true));
        return new(length, modified, DateTimeOffset.UtcNow, HostsFileParser.Parse(text, remaining));
    }
}
