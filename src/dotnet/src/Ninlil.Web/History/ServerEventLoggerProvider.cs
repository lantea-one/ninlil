using Microsoft.Extensions.Logging.Abstractions;

// Define our namespace.
namespace Ninlil.Web.History;

/// <summary>
///     Converts warnings and failures from Ninlil server components into fixed events for
///     the console history without evaluating log state, arguments, scopes or exceptions.
/// </summary>
public sealed class ServerEventLoggerProvider(HistoryBuffer history) : ILoggerProvider
{
    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName)
    {
        if (categoryName.StartsWith("Ninlil.Dns.Server.Cluster.", StringComparison.Ordinal))
            return new EventLogger(history, ServerEvent.ClusterWarning, ServerEvent.ClusterError);
        if (categoryName.StartsWith("Ninlil.Dns.Server.Forwarding.", StringComparison.Ordinal))
            return new EventLogger(
                history,
                ServerEvent.ForwarderWarning,
                ServerEvent.ForwarderError
            );
        if (
            categoryName.StartsWith("Ninlil.Dns.Server.", StringComparison.Ordinal)
            || categoryName.StartsWith("Ninlil.Dns.Protocol.", StringComparison.Ordinal)
        )
            return new EventLogger(history, ServerEvent.DnsWarning, ServerEvent.DnsError);
        if (
            categoryName.StartsWith("Ninlil.Dhcp.Server.", StringComparison.Ordinal)
            || categoryName.StartsWith("Ninlil.Dhcp.Protocol.", StringComparison.Ordinal)
        )
            return new EventLogger(history, ServerEvent.DhcpWarning, ServerEvent.DhcpError);

        // Persisting the history can itself fail during a database outage. Excluding the
        // writer and storage categories keeps that failure from scheduling another write.
        if (
            (
                categoryName == "Ninlil.Web"
                || categoryName.StartsWith("Ninlil.Web.", StringComparison.Ordinal)
            ) && !categoryName.StartsWith("Ninlil.Web.History.", StringComparison.Ordinal)
        )
            return new EventLogger(history, ServerEvent.WebWarning, ServerEvent.WebError);
        return NullLogger.Instance;
    }

    /// <inheritdoc />
    public void Dispose() { }

    /// <summary>Queues warnings and failures for one server component using finite event kinds.</summary>
    private sealed class EventLogger(HistoryBuffer history, ServerEvent warning, ServerEvent error)
        : ILogger
    {
        /// <inheritdoc />
        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) =>
            logLevel is LogLevel.Warning or LogLevel.Error or LogLevel.Critical;

        /// <inheritdoc />
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception exception,
            Func<TState, Exception, string> formatter
        )
        {
            if (IsEnabled(logLevel))
                history.Server(
                    logLevel == LogLevel.Warning ? warning : error,
                    critical: logLevel == LogLevel.Critical
                );
        }
    }
}
