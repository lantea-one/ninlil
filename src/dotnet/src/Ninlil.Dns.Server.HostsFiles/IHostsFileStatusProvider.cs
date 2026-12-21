// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>Exposes load diagnostics to the node's settings API without disclosing file contents.</summary>
public interface IHostsFileStatusProvider
{
    /// <summary>One result per configured path, in lookup order.</summary>
    IReadOnlyList<HostsFileStatus> Status { get; }
}

/// <summary>Summarizes the files served by one configured path in the current snapshot.</summary>
/// <param name="Path">The configured absolute path.</param>
/// <param name="Kind">File, Directory or Missing.</param>
/// <param name="EntriesLoaded">Name and address pairs in use, including retained entries.</param>
/// <param name="InvalidLines">Malformed lines in the last successful reads.</param>
/// <param name="LastLoadUtc">Time of the most recent successful load, if any.</param>
/// <param name="LastError">A content-free diagnostic, or null after a successful read.</param>
public sealed record HostsFileStatus(
    string Path,
    string Kind,
    int EntriesLoaded,
    int InvalidLines,
    DateTimeOffset? LastLoadUtc,
    string LastError
);
