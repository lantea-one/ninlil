using System.Net;
using Microsoft.AspNetCore.Mvc;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Core.ClientSchedule;
using Ninlil.Dns.Server.Core.Filtering;
using Ninlil.Web.Examples.FilterCheck;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Explains a domain decision using the live filter indexes and the schedule engine.
///     The check sends no upstream query and writes no query-log entry.
/// </summary>
[ApiController]
[Route("api/filter-check")]
public sealed class FilterCheckController(
    IDnsFilterEngine filter,
    IDnsClientScheduleEngine schedules
) : ControllerBase
{
    /// <summary>
    ///     Checks the assigned domain lists or, with <c>allLists</c>, every enabled domain
    ///     list. The verdict includes a current pause or schedule when a client address is
    ///     supplied. Response filtering and network access checks are outside this check.
    ///     Requires <c>filterlists:read</c>. An invalid domain or address returns 400.
    /// </summary>
    [HttpPost]
    [RequirePermission("filterlists:read")]
    [SwaggerRequestExample(typeof(FilterCheckRequest), typeof(FilterCheckRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(FilterCheckResultExample))]
    public async Task<ActionResult<FilterCheckResult>> Check(
        FilterCheckRequest request,
        CancellationToken stoppingToken
    )
    {
        DnsName name = FilterDomainInput.Parse(request?.Domain);
        IPAddress address = null;
        if (
            !string.IsNullOrWhiteSpace(request.ClientAddress)
            && !IPAddress.TryParse(request.ClientAddress.Trim(), out address)
        )
            throw new ValidationException("'clientAddress' must be an IPv4 or IPv6 address.");

        if (address?.IsIPv4MappedToIPv6 == true)
            address = address.MapToIPv4();

        string clientId = string.IsNullOrWhiteSpace(request.ClientId)
            ? null
            : request.ClientId.Trim();
        DnsClientScheduleDecision schedule = address is null
            ? DnsClientScheduleDecision.Allowed
            : await schedules.EvaluateAsync(address, DateTimeOffset.UtcNow, stoppingToken);
        DnsDomainExplanation explanation = await filter.ExplainDomainAsync(
            name,
            address,
            clientId,
            request.AllLists,
            stoppingToken
        );

        // The schedule reason can include client identifiers. A list reader only needs the kind.
        return Ok(
            new FilterCheckResult(
                schedule.IsBlocked || explanation.IsBlocked ? "Blocked" : "Allowed",
                explanation.FilteringEnabled,
                explanation.Matches,
                schedule.Kind
            )
        );
    }
}
