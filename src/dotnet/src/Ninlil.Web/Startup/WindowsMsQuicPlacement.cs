using System.Security.Cryptography;
using Ninlil.Dns.Server.Core.Transport;

// Define our namespace.
namespace Ninlil.Web.Startup;

/// <summary>
///     Places the Windows runtime pack's QUIC library beside the single-file executable before
///     the first platform probe. The host reports any failure once logging is available.
/// </summary>
/// <param name="Warning">The operator's recovery instructions when QUIC is blocked.</param>
internal sealed record WindowsMsQuicPlacement(string Warning)
{
    private const string FileName = "msquic.dll";
    private static readonly WindowsMsQuicPlacement Ready = new(Warning: null);

    /// <summary>Whether the process may initialize System.Net.Quic.</summary>
    internal bool CanLoad => Warning == null;

    /// <summary>Runs before host construction, including any HTTP clients created during startup.</summary>
    internal static WindowsMsQuicPlacement Apply()
    {
        if (!OperatingSystem.IsWindows())
            return Ready;

        using Stream resource = typeof(WindowsMsQuicPlacement).Assembly.GetManifestResourceStream(
            "Ninlil.Web.msquic.dll"
        );
        if (resource == null)
            return Ready;

        byte[] embedded = new byte[checked((int)resource.Length)];
        resource.ReadExactly(embedded);
        WindowsMsQuicPlacement result = Ensure(AppContext.BaseDirectory, embedded);
        if (!result.CanLoad)
        {
            QuicRuntime.Block();
            AppContext.SetSwitch("System.Net.SocketsHttpHandler.Http3Support", false);
        }
        return result;
    }

    /// <summary>Preserves a matching installation, including one in a read-only program directory.</summary>
    internal static WindowsMsQuicPlacement Ensure(string directory, byte[] embedded)
    {
        if (embedded == null)
            return Ready;

        string library = Path.Combine(directory, FileName);
        string temporary = Path.Combine(directory, $".{FileName}.{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            if (File.Exists(library))
            {
                using FileStream installed = File.OpenRead(library);
                if (
                    installed.Length == embedded.Length
                    && SHA256.HashData(installed).AsSpan().SequenceEqual(SHA256.HashData(embedded))
                )
                    return Ready;
            }

            // Only a complete library may appear under the name the native loader probes.
            using (
                FileStream output = new(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                created = true;
                output.Write(embedded);
            }
            File.Move(temporary, library, overwrite: true);
            return Ready;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (created)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception cleanup)
                    when (cleanup is IOException or UnauthorizedAccessException)
                {
                    // The temporary name cannot be loaded. Preserve the placement error.
                }
            }

            return new(
                $"QUIC is disabled. Place the matching {FileName} in '{directory}' and restart Ninlil. {error.Message}"
            );
        }
    }
}
