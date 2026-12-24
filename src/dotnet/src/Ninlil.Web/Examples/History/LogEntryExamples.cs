using Ninlil.Dns.Common.Enum;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.History;

/// <summary>Shows how the audit endpoint identifies a completed management request.</summary>
public sealed class AuditLogPageExample : IExamplesProvider<PagedResult<LogEntryDetail>>
{
    /// <inheritdoc />
    public PagedResult<LogEntryDetail> GetExamples() =>
        new(
            [
                new LogEntryDetail(
                    Guid.Parse("98e9a028-bc08-41ba-b607-0403108c6011"),
                    DateTimeOffset.Parse("2026-09-01T12:00:00Z"),
                    LogSeverityEnum.Information,
                    "Roles.Create",
                    Guid.Parse("273931c4-25c3-464d-b800-3a301f3586c2"),
                    null,
                    "POST",
                    201
                ),
            ],
            0,
            50,
            1
        );
}

/// <summary>Shows how the server endpoint describes a lifecycle event.</summary>
public sealed class ServerLogPageExample : IExamplesProvider<PagedResult<LogEntryDetail>>
{
    /// <inheritdoc />
    public PagedResult<LogEntryDetail> GetExamples() =>
        new(
            [
                new LogEntryDetail(
                    Guid.Parse("a5a10a17-7456-4b54-9916-b98b0d5944ae"),
                    DateTimeOffset.Parse("2026-09-01T12:00:00Z"),
                    LogSeverityEnum.Information,
                    "The server started.",
                    null,
                    null,
                    null,
                    null
                ),
            ],
            0,
            50,
            1
        );
}
