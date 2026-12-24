using Microsoft.Extensions.Logging;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Web.History;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Uses an isolated history buffer to verify server event classification, source filtering
///     and the boundary around arbitrary log state.
/// </summary>
[Collection(WebTestCollection.Name)]
public class ServerEventLoggerProviderTests
{
    /// <summary>Only the fixed event name and severity enter the server history.</summary>
    [Theory]
    [InlineData(
        "Ninlil.Dns.Server.Cluster.Heartbeat",
        LogLevel.Warning,
        ServerEvent.ClusterWarning,
        LogSeverityEnum.Warning
    )]
    [InlineData(
        "Ninlil.Dns.Server.Forwarding.Checker",
        LogLevel.Error,
        ServerEvent.ForwarderError,
        LogSeverityEnum.Error
    )]
    [InlineData(
        "Ninlil.Dns.Protocol.Plain.Listener",
        LogLevel.Critical,
        ServerEvent.DnsError,
        LogSeverityEnum.Critical
    )]
    [InlineData(
        "Ninlil.Dhcp.Server.Core.Controller",
        LogLevel.Warning,
        ServerEvent.DhcpWarning,
        LogSeverityEnum.Warning
    )]
    [InlineData("Ninlil.Web", LogLevel.Error, ServerEvent.WebError, LogSeverityEnum.Error)]
    public void Log_ManagementHostWarningOrError_UsesStaticSummary(
        string category,
        LogLevel level,
        ServerEvent kind,
        LogSeverityEnum severity
    )
    {
        HistoryBuffer history = new();
        using ServerEventLoggerProvider provider = new(history);
        ILogger logger = provider.CreateLogger(category);
        const string secret = "diagnostic text containing a credential";
        logger.Log(
            level,
            new EventId(4321, secret),
            secret,
            new InvalidOperationException(secret),
            (_, _) =>
                throw new InvalidOperationException(
                    "The history logger must never invoke the formatter."
                )
        );

        Assert.True(history.TryReadServer(out LogEntity entry));
        Assert.Equal(kind.ToString(), entry.Message);
        Assert.Equal(severity, entry.Severity);
        Assert.Equal(HistoryBuffer.ServerCategory, entry.Category);
        Assert.Null(entry.Exception);
        Assert.Null(entry.PropertiesJson);
        Assert.False(history.TryReadServer(out _));
    }

    /// <summary>Routine logs and failures from the history writer or its storage never enqueue rows.</summary>
    [Theory]
    [InlineData("Ninlil.Web.Controllers.Example", LogLevel.Information)]
    [InlineData("Ninlil.Web.History.HistoryWriter", LogLevel.Error)]
    [InlineData("Ninlil.Dns.Data.EntityFrameworkCore.Repository.LogRepository", LogLevel.Error)]
    [InlineData("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Critical)]
    public void Log_UnselectedLevelOrCategory_SkipsHistory(string category, LogLevel level)
    {
        HistoryBuffer history = new();
        using ServerEventLoggerProvider provider = new(history);
        provider.CreateLogger(category).Log(level, "Ignored input text");
        Assert.False(history.TryReadServer(out _));
    }

    /// <summary>The host logging policy still controls events from the provider.</summary>
    [Fact]
    public void Log_BelowConfiguredProviderThreshold_SkipsHistory()
    {
        HistoryBuffer history = new();
        using ILoggerFactory factory = LoggerFactory.Create(builder =>
            builder
                .AddProvider(new ServerEventLoggerProvider(history))
                .SetMinimumLevel(LogLevel.Error)
        );

        ILogger logger = factory.CreateLogger("Ninlil.Web");
        logger.LogWarning("This warning is filtered by the host.");
        Assert.False(history.TryReadServer(out _));
        logger.LogError("This error reaches the provider.");
        Assert.True(history.TryReadServer(out _));
    }
}
