using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>One server event or completed administrative action, with only the fields intended for the console.</summary>
/// <param name="Id">Stable identifier of the recorded event.</param>
/// <param name="TimestampUtc">Time of the event in UTC.</param>
/// <param name="Severity">Event level. Administrative actions use Information.</param>
/// <param name="Message">The controller and action name or a static server event description.</param>
/// <param name="ActorId">Account that performed the action, including the owner of an API token.</param>
/// <param name="TargetId">A resource identifier when the action route supplies one.</param>
/// <param name="Method">HTTP method of the action.</param>
/// <param name="StatusCode">HTTP outcome. A 202 means the server accepted work.</param>
public sealed record LogEntryDetail(
    Guid Id,
    DateTimeOffset TimestampUtc,
    LogSeverityEnum Severity,
    string Message,
    Guid? ActorId,
    Guid? TargetId,
    string Method,
    int? StatusCode
);
