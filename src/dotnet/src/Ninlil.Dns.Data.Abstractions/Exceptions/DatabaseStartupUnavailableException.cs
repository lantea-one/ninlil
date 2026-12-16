using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Exceptions;

/// <summary>
///     Signals that the first database operations cannot reach the configured primary. The host
///     reports the operator-facing message and exits with a code that permits supervisor retries.
/// </summary>
public sealed class DatabaseStartupUnavailableException : Exception
{
    /// <summary>
    ///     The retryable host exit code. The shipped systemd units allow a restart on this code.
    /// </summary>
    public const int ExitCode = 1;

    /// <summary>
    ///     Describes the failed probe without exposing connection data from the provider.
    /// </summary>
    /// <param name="engine">The storage engine that cannot be reached.</param>
    public DatabaseStartupUnavailableException(StorageEngineEnum engine)
        : base(
            $"{engine} storage could not be reached. Check NINLIL_STORAGE_CONNECTION_STRING "
                + (
                    engine == StorageEngineEnum.Sqlite
                        ? "and verify that the configured database path is accessible."
                        : "and verify that the primary database server is running and reachable."
                )
        ) { }
}
