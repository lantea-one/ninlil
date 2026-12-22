using Ninlil.Dns.Common.IO;

// Define our namespace.
namespace Ninlil.Dns.Common.Tests.IO;

/// <summary>
///     This class tests <see cref="AtomicFile" /> against real files in a temporary directory:
///     content, Unix file modes (checked with <see cref="File.GetUnixFileMode(string)" />, so the
///     mode tests return early on Windows), cleanup of temporary files and the per-path lock.
/// </summary>
public sealed class AtomicFileTests : IDisposable
{
    private readonly string _directory = Directory
        .CreateTempSubdirectory("ninlil-atomicfile-tests-")
        .FullName;

    private string TargetPath => Path.Combine(_directory, "target.bin");

    /// <summary>Removes the temporary directory that isolates this test case's writes.</summary>
    public void Dispose() => TemporaryFiles.DeleteDirectory(_directory);

    private string[] TempFiles() =>
        [.. Directory.GetFiles(_directory, "*.tmp", SearchOption.AllDirectories)];

    /// <summary>
    ///     Replaces a longer existing file with the requested bytes and leaves no staging file.
    /// </summary>
    [Fact]
    public void WrittenContentRoundTripsAndReplacesAnExistingFile()
    {
        File.WriteAllBytes(TargetPath, [9, 9, 9, 9, 9]);

        AtomicFile.WriteAllBytes(TargetPath, [1, 2, 3], AtomicFilePermissions.OwnerOnly);

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(TargetPath));
        Assert.Empty(TempFiles());
    }

    /// <summary>
    ///     Releases a reader that blocks delete sharing and checks that the replacement completes
    ///     without temporary files.
    /// </summary>
    [Fact]
    public async Task AWriteWaitsForAReaderThatBlocksDeleteSharingAndThenReplacesTheFile()
    {
        File.WriteAllBytes(TargetPath, [9, 9, 9]);

        // The sharing the configuration provider's file reader uses: other handles may read and
        // write but not delete or rename. On Windows that blocks File.Replace until it closes.
        FileStream reader = new(TargetPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Task release = Task.Run(async () =>
        {
            await Task.Delay(300);
            reader.Dispose();
        });

        AtomicFile.WriteAllBytes(TargetPath, [1, 2, 3], AtomicFilePermissions.PreserveExisting);
        await release;

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(TargetPath));
        Assert.Empty(TempFiles());
    }

    /// <summary>
    ///     Fails with an I/O exception when a Windows reader holds the destination open through the
    ///     retry period, and removes the staged file.
    /// </summary>
    [Fact]
    public void AWriteGivesUpAfterABoundedWaitWhenAReaderNeverReleasesTheFile()
    {
        // Windows only: on Unix a rename-over succeeds while the file is open.
        if (!OperatingSystem.IsWindows())
            return;

        File.WriteAllBytes(TargetPath, [9, 9, 9]);

        using FileStream reader = new(
            TargetPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite
        );

        Assert.Throws<IOException>(() =>
            AtomicFile.WriteAllBytes(TargetPath, [1], AtomicFilePermissions.PreserveExisting)
        );

        Assert.Empty(TempFiles());
    }

    /// <summary>
    ///     Writes readable bytes inside a missing directory hierarchy and cleans up the staging
    ///     file.
    /// </summary>
    [Fact]
    public async Task AsyncWriteRoundTripsAndCreatesMissingDirectories()
    {
        string nested = Path.Combine(_directory, "a", "b", "file.bin");

        await AtomicFile.WriteAllBytesAsync(
            nested,
            new byte[] { 4, 5 },
            AtomicFilePermissions.OwnerOnly
        );

        Assert.Equal(new byte[] { 4, 5 }, await File.ReadAllBytesAsync(nested));
        Assert.Empty(TempFiles());
    }

    /// <summary>Gives a newly written Unix file only owner read and write permissions.</summary>
    [Fact]
    public void ANewOwnerOnlyFileIsMode0600()
    {
        if (OperatingSystem.IsWindows())
            return;

        AtomicFile.WriteAllBytes(TargetPath, [1], AtomicFilePermissions.OwnerOnly);

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(TargetPath)
        );
    }

    /// <summary>
    ///     Removes group and other read access when replacing a Unix file in owner-only mode.
    /// </summary>
    [Fact]
    public void OwnerOnlyNarrowsAnExistingWiderFile()
    {
        if (OperatingSystem.IsWindows())
            return;

        File.WriteAllBytes(TargetPath, [1]);
        File.SetUnixFileMode(
            TargetPath,
            UnixFileMode.UserRead
                | UnixFileMode.UserWrite
                | UnixFileMode.GroupRead
                | UnixFileMode.OtherRead
        );

        AtomicFile.WriteAllBytes(TargetPath, [2], AtomicFilePermissions.OwnerOnly);

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(TargetPath)
        );
    }

    /// <summary>
    ///     Keeps group read permission through replacement and verifies that the file contains the
    ///     new bytes.
    /// </summary>
    [Fact]
    public void PreserveExistingKeepsAGroupReadableMode()
    {
        if (OperatingSystem.IsWindows())
            return;

        UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.WriteAllBytes(TargetPath, [1]);
        File.SetUnixFileMode(TargetPath, mode);

        AtomicFile.WriteAllBytes(TargetPath, [2], AtomicFilePermissions.PreserveExisting);

        Assert.Equal(mode, File.GetUnixFileMode(TargetPath));
        Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(TargetPath));
    }

    /// <summary>
    ///     Uses owner-only permissions when there is no existing destination mode to preserve.
    /// </summary>
    [Fact]
    public void PreserveExistingGives0600ToAFileThatDoesNotExistYet()
    {
        if (OperatingSystem.IsWindows())
            return;

        AtomicFile.WriteAllBytes(TargetPath, [1], AtomicFilePermissions.PreserveExisting);

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite,
            File.GetUnixFileMode(TargetPath)
        );
    }

    /// <summary>
    ///     Keeps a newly created Unix directory private when creating its first owner-only file.
    /// </summary>
    [Fact]
    public void AMissingDirectoryIsCreatedOwnerOnlyForOwnerOnlyFiles()
    {
        if (OperatingSystem.IsWindows())
            return;

        string nested = Path.Combine(_directory, "secret", "file.bin");

        AtomicFile.WriteAllBytes(nested, [1], AtomicFilePermissions.OwnerOnly);

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.GetDirectoryName(nested))
        );
    }

    /// <summary>
    ///     Discards uncommitted staged bytes and removes the staging file when the stage is
    ///     disposed.
    /// </summary>
    [Fact]
    public void ADisposedUncommittedStageLeavesTheTargetUnchangedAndNoTempFile()
    {
        File.WriteAllBytes(TargetPath, [7]);

        using (
            StagedFile staged = AtomicFile.Stage(
                TargetPath,
                [1, 2],
                AtomicFilePermissions.OwnerOnly
            )
        )
            Assert.Single(TempFiles());

        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(TargetPath));
        Assert.Empty(TempFiles());
    }

    /// <summary>
    ///     Keeps the live destination readable with its existing content until the staged write
    ///     commits.
    /// </summary>
    [Fact]
    public void TheTargetIsUntouchedUntilCommit()
    {
        File.WriteAllBytes(TargetPath, [7]);

        using StagedFile staged = AtomicFile.Stage(
            TargetPath,
            [1, 2],
            AtomicFilePermissions.OwnerOnly
        );
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(TargetPath));

        staged.Commit();

        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(TargetPath));
        Assert.Empty(TempFiles());
    }

    /// <summary>
    ///     Uses a destination directory to force commit failure, then checks that the directory
    ///     remains and the stage is cleaned up.
    /// </summary>
    [Fact]
    public void AFailedCommitLeavesTheTargetIntactAndRemovesTheTempFile()
    {
        // A directory at the target path makes the rename fail.
        Directory.CreateDirectory(TargetPath);

        Assert.ThrowsAny<Exception>(() =>
            AtomicFile.WriteAllBytes(TargetPath, [1], AtomicFilePermissions.OwnerOnly)
        );

        Assert.True(Directory.Exists(TargetPath));
        Assert.Empty(TempFiles());
    }

    /// <summary>
    ///     Shares a synchronization lock across equivalent path spellings and separates locks for
    ///     different targets.
    /// </summary>
    [Fact]
    public void ThePathLockIsTheSameInstanceForTwoSpellingsOfOnePath()
    {
        string plain = Path.Combine(_directory, "a", "f");
        string roundabout = Path.Combine(_directory, "a", "..", "a", "f");

        Assert.Same(AtomicFile.GetPathLock(plain), AtomicFile.GetPathLock(roundabout));
        Assert.NotSame(
            AtomicFile.GetPathLock(plain),
            AtomicFile.GetPathLock(Path.Combine(_directory, "a", "g"))
        );
    }
}
