using System.Net.Sockets;
using Microsoft.Extensions.Logging;

// Define our namespace.
namespace Ninlil.Dns.Protocol.Plain.Tests.Fakes;

/// <summary>
///     This class is an <see cref="ILogger{TCategoryName}" /> that keeps every formatted message
///     with its level, so a test can assert on what was reported and how loudly.
/// </summary>
public sealed class CapturingLogger<T> : ILogger<T>
{
    private readonly List<(LogLevel Level, string Message)> _entries = [];

    /// <summary>
    ///     A port conflict on any address invalidates that shared port for the fixture.
    ///     Windows can report an exclusive bind or an excluded port as access denied.
    /// </summary>
    public bool HasPortConflict { get; private set; }

    /// <summary>Every entry logged so far, in order.</summary>
    public IReadOnlyList<(LogLevel Level, string Message)> Entries
    {
        get
        {
            lock (_entries)
                return [.. _entries];
        }
    }

    /// <summary>Every message logged at <see cref="LogLevel.Error" />.</summary>
    public IReadOnlyList<string> Errors =>
        [.. Entries.Where(entry => entry.Level == LogLevel.Error).Select(entry => entry.Message)];

    /// <inheritdoc />
    public IDisposable BeginScope<TState>(TState state)
        where TState : notnull => null;

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc />
    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception exception,
        Func<TState, Exception, string> formatter
    )
    {
        lock (_entries)
        {
            if (
                exception is SocketException socket
                && (
                    socket.SocketErrorCode == SocketError.AddressAlreadyInUse
                    || (
                        OperatingSystem.IsWindows()
                        && socket.SocketErrorCode == SocketError.AccessDenied
                    )
                )
            )
                HasPortConflict = true;

            _entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
