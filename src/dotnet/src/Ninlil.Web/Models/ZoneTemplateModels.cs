// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     Selects the zones and optional static locator records for
///     <c>POST /api/zones/templates/active-directory</c>.
/// </summary>
/// <param name="Domain">The fully qualified domain name for the new primary zone.</param>
/// <param name="Realm">The Kerberos realm whose principals can register their DNS records.</param>
/// <param name="DomainControllers">The optional domain controller hosts and addresses.</param>
/// <param name="AddLocatorRecords">
///     Whether to add static service locator records for the specified domain controllers.
///     Defaults to <see langword="false" />.
/// </param>
public record ActiveDirectoryZoneTemplateRequest(
    string Domain,
    string Realm,
    IReadOnlyList<ActiveDirectoryControllerRequest> DomainControllers = null,
    bool AddLocatorRecords = false
);

/// <summary>
///     Supplies a domain controller's DNS hostname and optional addresses for the
///     Active Directory zone template.
/// </summary>
/// <param name="HostName">A fully qualified controller hostname beneath the new domain.</param>
/// <param name="Addresses">IPv4 or IPv6 addresses. Static locator targets require at least one address.</param>
public record ActiveDirectoryControllerRequest(
    string HostName,
    IReadOnlyList<string> Addresses = null
);

/// <summary>
///     Identifies both zones created by <c>POST /api/zones/templates/active-directory</c>.
/// </summary>
/// <param name="DomainZoneId">The identifier of the domain zone.</param>
/// <param name="MsdcsZoneId">The identifier of the separate <c>_msdcs</c> zone.</param>
public record ActiveDirectoryZoneTemplateResponse(Guid DomainZoneId, Guid MsdcsZoneId);
