using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Web.Examples.History;
using Ninlil.Web.History;
using Ninlil.Web.Models;
using Ninlil.Web.Routing;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Pages through recent host activity. Each route fixes its category before querying so
///     a reader of one history cannot select the other by changing a filter.
/// </summary>
[ApiController]
[Route("api/logs")]
public sealed class LogsController(ILogRepository logs, IActionDescriptorCollectionProvider actions)
    : ControllerBase
{
    /// <summary>
    ///     Returns completed administrative operations, newest first. Requires auditlog:read.
    ///     The optional time bounds are inclusive. The default window covers the last 30 days.
    /// </summary>
    [HttpGet("audit")]
    [ReadFromReplica]
    [RequirePermission("auditlog:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(AuditLogPageExample))]
    public Task<ActionResult<PagedResult<LogEntryDetail>>> Audit(
        [FromQuery] DateTimeOffset? fromUtc,
        [FromQuery] DateTimeOffset? toUtc,
        [FromQuery] LogSeverityEnum? minimumSeverity,
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    ) =>
        SearchAsync(
            HistoryBuffer.AuditCategory,
            fromUtc,
            toUtc,
            minimumSeverity,
            pagination,
            stoppingToken
        );

    /// <summary>
    ///     Returns selected server event summaries, newest first. Requires serverlog:read.
    ///     The optional time bounds are inclusive. The default window covers the last 30 days.
    /// </summary>
    [HttpGet("server")]
    [ReadFromReplica]
    [RequirePermission("serverlog:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ServerLogPageExample))]
    public Task<ActionResult<PagedResult<LogEntryDetail>>> Server(
        [FromQuery] DateTimeOffset? fromUtc,
        [FromQuery] DateTimeOffset? toUtc,
        [FromQuery] LogSeverityEnum? minimumSeverity,
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    ) =>
        SearchAsync(
            HistoryBuffer.ServerCategory,
            fromUtc,
            toUtc,
            minimumSeverity,
            pagination,
            stoppingToken
        );

    private async Task<ActionResult<PagedResult<LogEntryDetail>>> SearchAsync(
        string category,
        DateTimeOffset? fromUtc,
        DateTimeOffset? toUtc,
        LogSeverityEnum? minimumSeverity,
        PaginationQuery pagination,
        CancellationToken stoppingToken
    )
    {
        DateTimeOffset end = toUtc?.ToUniversalTime() ?? DateTimeOffset.UtcNow;
        DateTimeOffset start =
            fromUtc?.ToUniversalTime()
            ?? (
                end > DateTimeOffset.MinValue.AddDays(30)
                    ? end.AddDays(-30)
                    : DateTimeOffset.MinValue
            );
        if (start > end || end - start > TimeSpan.FromDays(31))
            throw new ValidationException("Choose an ordered time range of at most 31 days.");
        LogSeverityEnum level = minimumSeverity ?? LogSeverityEnum.Trace;
        (int skip, int take) = pagination.Normalize();
        IReadOnlyList<LogEntity> page = await logs.SearchAsync(
            start,
            end,
            level,
            category,
            skip,
            take,
            stoppingToken
        );
        int total = await logs.CountAsync(start, end, level, category, stoppingToken);
        HashSet<string> names =
            category == HistoryBuffer.AuditCategory
                ? actions
                    .ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
                    .Select(a => $"{a.ControllerName}.{a.ActionName}")
                    .ToHashSet(StringComparer.Ordinal)
                : null;
        return Ok(
            new PagedResult<LogEntryDetail>(
                [.. page.Select(entry => Detail(entry, names))],
                skip,
                take,
                total
            )
        );
    }

    private static LogEntryDetail Detail(LogEntity entry, HashSet<string> names)
    {
        // Stored log rows may predate the current writer. Never pass through arbitrary
        // messages, exception details, or untyped properties from those rows.
        string message = names is null
            ? ServerEventMessages.Describe(entry.Message)
            : "Unrecognized administrative operation.";
        AuditMetadata audit = null;
        if (names?.Contains(entry.Message) == true && entry.PropertiesJson is { Length: <= 512 })
        {
            try
            {
                AuditMetadata fields = JsonSerializer.Deserialize<AuditMetadata>(
                    entry.PropertiesJson
                );
                if (
                    fields
                        is {
                            Method: "POST" or "PUT" or "PATCH" or "DELETE",
                            StatusCode: >= 200 and < 300
                        }
                    && fields.ActorId != Guid.Empty
                )
                {
                    message = entry.Message;
                    audit = fields;
                }
            }
            catch (JsonException)
            {
                // A malformed row still occupies its place in the page and total.
            }
        }
        return new LogEntryDetail(
            entry.Id,
            entry.TimestampUtc.ToUniversalTime(),
            entry.Severity,
            message,
            audit?.ActorId,
            audit?.TargetId,
            audit?.Method,
            audit?.StatusCode
        );
    }
}
