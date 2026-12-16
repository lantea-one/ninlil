using Microsoft.AspNetCore.Mvc;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Authoritative.Templates;
using Ninlil.Web.Examples.Zones;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Creates related DNS zones and their initial records through a single template operation.
/// </summary>
/// <param name="templateService">Creates and bootstraps Active Directory zones together.</param>
[ApiController]
[Route("api/zones/templates")]
public class ZoneTemplatesController(ActiveDirectoryZoneTemplateService templateService)
    : ControllerBase
{
    /// <summary>
    ///     Creates the domain and its <c>_msdcs</c> zone with secure dynamic updates and aging.
    ///     Returns 400 for invalid settings and 409 if either zone exists or the storage
    ///     engine cannot create the zones atomically. Requires <c>zones:write</c>.
    /// </summary>
    [HttpPost("active-directory")]
    [RequirePermission("zones:write")]
    [ProducesResponseType<ActiveDirectoryZoneTemplateResponse>(StatusCodes.Status201Created)]
    [SwaggerRequestExample(
        typeof(ActiveDirectoryZoneTemplateRequest),
        typeof(ActiveDirectoryZoneTemplateRequestExample)
    )]
    [SwaggerResponseExample(
        StatusCodes.Status201Created,
        typeof(ActiveDirectoryZoneTemplateResponseExample)
    )]
    public async Task<ActionResult<ActiveDirectoryZoneTemplateResponse>> CreateActiveDirectory(
        ActiveDirectoryZoneTemplateRequest request,
        CancellationToken stoppingToken
    )
    {
        if (string.IsNullOrWhiteSpace(request?.Domain))
            throw new ValidationException("'domain' is required.");

        if (string.IsNullOrWhiteSpace(request.Realm))
            throw new ValidationException("'realm' is required.");

        List<ActiveDirectoryController> controllers = [];
        foreach (ActiveDirectoryControllerRequest controller in request.DomainControllers ?? [])
        {
            if (string.IsNullOrWhiteSpace(controller?.HostName))
                throw new ValidationException("Each domain controller requires a 'hostName'.");

            if (controller.Addresses?.Any(string.IsNullOrWhiteSpace) == true)
                throw new ValidationException(
                    "A domain controller's 'addresses' list must contain only nonempty strings."
                );

            controllers.Add(
                new ActiveDirectoryController(controller.HostName, controller.Addresses ?? [])
            );
        }

        try
        {
            (Guid domainZoneId, Guid msdcsZoneId) = await templateService.CreateAsync(
                request.Domain,
                request.Realm,
                controllers,
                request.AddLocatorRecords,
                stoppingToken
            );

            return CreatedAtAction(
                nameof(ZonesController.Get),
                "Zones",
                new { id = domainZoneId },
                new ActiveDirectoryZoneTemplateResponse(domainZoneId, msdcsZoneId)
            );
        }
        catch (NotSupportedException)
        {
            throw new ConflictException(
                "Creating Active Directory zones requires a storage engine that supports transactions."
            );
        }
    }
}
