using System.Text.Json;
using System.Threading.Channels;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Web.History;

/// <summary>
///     Reserves independent space for completed management actions and server events.
///     Neither the request path nor an application logger waits for the database.
/// </summary>
public sealed class HistoryBuffer
{
    /// <summary>Only the management action filter supplies entries in this category.</summary>
    public const string AuditCategory = "Ninlil.AdminAudit";

    /// <summary>Only static server event codes belong to this category.</summary>
    public const string ServerCategory = "Ninlil.ServerEvent";

    private readonly Channel<LogEntity> audit = Channel.CreateBounded<LogEntity>(1024);
    private readonly Channel<LogEntity> server = Channel.CreateBounded<LogEntity>(1024);
    private long dropped;

    /// <summary>Queues the action identity and response metadata without capturing arguments.</summary>
    public void Audit(string operation, Guid actorId, Guid? targetId, string method, int statusCode)
    {
        LogEntity entry = Create(AuditCategory, operation, LogSeverityEnum.Information);
        entry.PropertiesJson = JsonSerializer.Serialize(
            new AuditMetadata(actorId, targetId, method, statusCode)
        );
        if (!audit.Writer.TryWrite(entry))
            Interlocked.Increment(ref dropped);
    }

    /// <summary>Queues an application event without storing formatted log text.</summary>
    public void Server(ServerEvent kind, bool critical = false)
    {
        LogSeverityEnum severity = kind switch
        {
            ServerEvent.HostStarted or ServerEvent.HostStopping => LogSeverityEnum.Information,
            ServerEvent.ClusterWarning
            or ServerEvent.ForwarderWarning
            or ServerEvent.DnsWarning
            or ServerEvent.DhcpWarning
            or ServerEvent.WebWarning => LogSeverityEnum.Warning,
            _ => critical ? LogSeverityEnum.Critical : LogSeverityEnum.Error,
        };
        if (!server.Writer.TryWrite(Create(ServerCategory, kind.ToString(), severity)))
            Interlocked.Increment(ref dropped);
    }

    /// <summary>Takes a management entry for the next database batch.</summary>
    public bool TryReadAudit(out LogEntity entry) => audit.Reader.TryRead(out entry);

    /// <summary>Takes a server entry for the next database batch.</summary>
    public bool TryReadServer(out LogEntity entry) => server.Reader.TryRead(out entry);

    /// <summary>Reports queue overflow once per writer interval.</summary>
    public long TakeDroppedCount() => Interlocked.Exchange(ref dropped, 0);

    private static LogEntity Create(string category, string message, LogSeverityEnum severity)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new LogEntity
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = now,
            TimestampUtc = now,
            Severity = severity,
            Category = category,
            Message = message,
        };
    }
}

/// <summary>Typed fields the audit viewer can disclose about a successful operation.</summary>
/// <param name="ActorId">The authenticated user's ID.</param>
/// <param name="TargetId">A resource ID when available in the route.</param>
/// <param name="Method">The HTTP method used for this operation.</param>
/// <param name="StatusCode">The successful HTTP outcome, including accepted work.</param>
internal sealed record AuditMetadata(Guid ActorId, Guid? TargetId, string Method, int StatusCode);
