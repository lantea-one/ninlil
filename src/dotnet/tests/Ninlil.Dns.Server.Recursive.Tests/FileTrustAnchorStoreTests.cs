using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Server.Recursive.Validation;

namespace Ninlil.Dns.Server.Recursive.Tests;

/// <summary>
///     This class tests <see cref="FileTrustAnchorStore" /> with a state file in a temporary
///     directory: a corrupt file is replaced by the seed rather than stopping the store from
///     being created.
/// </summary>
public sealed class FileTrustAnchorStoreTests : IDisposable
{
    private readonly string _statePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-dns-trust-anchor-tests-{Guid.NewGuid():N}.json"
    );

    /// <summary>Deletes the fixture directory and its state files.</summary>
    public void Dispose()
    {
        if (File.Exists(_statePath))
            File.Delete(_statePath);
    }

    /// <summary>
    ///     Checks that an invalid state file falls back to the built-in root trust anchors.
    /// </summary>
    [Fact]
    public void ACorruptStateFileIsReseededFromTheRootTrustAnchors()
    {
        File.WriteAllText(_statePath, "{ this is not json");

        FileTrustAnchorStore store = new(
            Options.Create(new RecursiveServerOptions { TrustAnchorStateFilePath = _statePath }),
            NullLogger<FileTrustAnchorStore>.Instance
        );

        Assert.NotEmpty(store.GetValidAnchors());

        // The seed is written back, so the next start loads it instead of the corrupt file.
        FileTrustAnchorStore reloaded = new(
            Options.Create(new RecursiveServerOptions { TrustAnchorStateFilePath = _statePath }),
            NullLogger<FileTrustAnchorStore>.Instance
        );
        Assert.Equal(
            store.GetAll().Select(anchor => anchor.KeyTag),
            reloaded.GetAll().Select(anchor => anchor.KeyTag)
        );
    }

    /// <summary>Saves and reloads anchor state without leaving a temporary file.</summary>
    [Fact]
    public void ASavedStateRoundTripsAndLeavesNoTempFile()
    {
        FileTrustAnchorStore store = new(
            Options.Create(new RecursiveServerOptions { TrustAnchorStateFilePath = _statePath }),
            NullLogger<FileTrustAnchorStore>.Instance
        );
        store.Save([.. store.GetAll().Take(1)]);

        FileTrustAnchorStore reloaded = new(
            Options.Create(new RecursiveServerOptions { TrustAnchorStateFilePath = _statePath }),
            NullLogger<FileTrustAnchorStore>.Instance
        );

        Assert.Equal(
            store.GetAll().Select(anchor => anchor.KeyTag),
            reloaded.GetAll().Select(anchor => anchor.KeyTag)
        );
        Assert.Empty(
            Directory.GetFiles(
                Path.GetDirectoryName(_statePath),
                $".{Path.GetFileName(_statePath)}.*"
            )
        );
    }

    /// <summary>Checks that validation sees only anchors in the valid or missing states.</summary>
    [Fact]
    public void GetValidAnchors_ReturnsValidAndMissingAnchorsOnly()
    {
        FileTrustAnchorStore store = new(
            Options.Create(new RecursiveServerOptions { TrustAnchorStateFilePath = _statePath }),
            NullLogger<FileTrustAnchorStore>.Instance
        );
        PersistedTrustAnchor seed = store.GetAll()[0];
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // One anchor per state; the key tags only tell them apart.
        store.Save([
            .. Enum.GetValues<TrustAnchorStateEnum>()
                .Select(
                    (state, index) =>
                        seed with
                        {
                            KeyTag = (ushort)(100 + index),
                            State = state,
                            FirstObservedUtc = now,
                        }
                ),
        ]);

        // RFC 5011 §4: a Missing key stays a trust point.
        Assert.Equal(
            [
                (ushort)(100 + (int)TrustAnchorStateEnum.Valid),
                (ushort)(100 + (int)TrustAnchorStateEnum.Missing),
            ],
            store.GetValidAnchors().Select(anchor => anchor.KeyTag).Order()
        );
    }
}
