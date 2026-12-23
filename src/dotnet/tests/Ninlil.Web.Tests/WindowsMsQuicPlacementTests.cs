using Ninlil.Web.Startup;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Uses stand-in library bytes in an isolated directory to test Windows startup without
///     loading a native library or changing the test process's QUIC support.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class WindowsMsQuicPlacementTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("ninlil-msquic-");
    private readonly byte[] embedded = [12, 34, 56, 78];
    private string Library => Path.Combine(directory.FullName, "msquic.dll");

    /// <summary>Without a bundled library the platform supplies QUIC as usual.</summary>
    [Fact]
    public void Ensure_NoResource_LeavesTheDirectoryAlone()
    {
        Assert.True(WindowsMsQuicPlacement.Ensure(directory.FullName, null).CanLoad);
        Assert.Empty(directory.GetFileSystemInfos());
    }

    /// <summary>A first start creates the runtime library beside the executable.</summary>
    [Fact]
    public void Ensure_MissingLibrary_WritesTheEmbeddedBytes()
    {
        var result = WindowsMsQuicPlacement.Ensure(directory.FullName, embedded);
        Assert.True(result.CanLoad);
        Assert.Equal(embedded, File.ReadAllBytes(Library));
        Assert.Single(directory.GetFiles());
    }

    /// <summary>An equal length does not make a different runtime library safe to load.</summary>
    [Fact]
    public void Ensure_DifferentHash_ReplacesTheLibrary()
    {
        File.WriteAllBytes(Library, [4, 3, 2, 1]);
        Assert.True(WindowsMsQuicPlacement.Ensure(directory.FullName, embedded).CanLoad);
        Assert.Equal(embedded, File.ReadAllBytes(Library));
        Assert.Single(directory.GetFiles());
    }

    /// <summary>An installer-provided library keeps its timestamp on startup.</summary>
    [Fact]
    public void Ensure_MatchingHash_PreservesTheInstalledFile()
    {
        File.WriteAllBytes(Library, embedded);
        File.SetLastWriteTimeUtc(Library, DateTime.UtcNow.AddDays(-1));
        DateTime before = File.GetLastWriteTimeUtc(Library);
        var result = WindowsMsQuicPlacement.Ensure(directory.FullName, embedded);
        Assert.True(result.CanLoad);
        Assert.Equal(before, File.GetLastWriteTimeUtc(Library));
    }

    /// <summary>When replacement fails, startup must block QUIC and name the repair location.</summary>
    [Fact]
    public void Ensure_WriteDenied_BlocksLoadingAndExplainsRecovery()
    {
        byte[] wrong = [4, 3, 2, 1];
        File.WriteAllBytes(Library, wrong);
        if (OperatingSystem.IsWindows())
            File.SetAttributes(Library, FileAttributes.ReadOnly);
        else
            File.SetUnixFileMode(
                directory.FullName,
                UnixFileMode.UserRead | UnixFileMode.UserExecute
            );
        try
        {
            // A root test process can override Unix directory permissions. Hold the file
            // exclusively in that case so the loader must still fail closed.
            WindowsMsQuicPlacement result;
            using (
                FileStream locked =
                    !OperatingSystem.IsWindows() && Environment.UserName == "root"
                        ? File.Open(Library, FileMode.Open, FileAccess.Read, FileShare.None)
                        : null
            )
                result = WindowsMsQuicPlacement.Ensure(directory.FullName, embedded);
            Assert.False(result.CanLoad);
            Assert.Contains(directory.FullName, result.Warning);
            Assert.Contains("msquic.dll", result.Warning);
            Assert.Equal(wrong, File.ReadAllBytes(Library));
            Assert.Single(directory.GetFiles());
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                File.SetAttributes(Library, FileAttributes.Normal);
            else
                File.SetUnixFileMode(
                    directory.FullName,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                );
        }
    }

    /// <summary>A failed rename cleans up the staged file even when the folder is writable.</summary>
    [Fact]
    public void Ensure_DirectoryAtLibraryPath_RemovesTemporaryFileAndBlocksLoading()
    {
        Directory.CreateDirectory(Library);
        var result = WindowsMsQuicPlacement.Ensure(directory.FullName, embedded);
        Assert.False(result.CanLoad);
        Assert.Empty(directory.GetFiles());
        Assert.True(Directory.Exists(Library));
    }

    /// <summary>Removes the per-test directory and its stand-in native files.</summary>
    public void Dispose() => directory.Delete(true);
}
