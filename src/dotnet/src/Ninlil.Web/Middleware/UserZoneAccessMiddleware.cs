using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Web.Controllers;
using Ninlil.Web.Extension;
using Ninlil.Web.Routing;

// Define our namespace.
namespace Ninlil.Web.Middleware;

/// <summary>
///     Narrows the permissions already checked by ASP.NET Core to the account's granted zones.
///     Runs before model binding so even a malformed body cannot distinguish a private zone
///     from a missing one. The same account lookup applies to JWTs and personal API tokens.
/// </summary>
/// <param name="next">Continues to storage routing and the authorized endpoint.</param>
public sealed class UserZoneAccessMiddleware(RequestDelegate next)
{
    private const string Prefix = PermissionPolicyProvider.PolicyPrefix;

    /// <summary>Loads current grants independently of replica selection and cached sign-in claims.</summary>
    public async Task InvokeAsync(HttpContext context, IServiceScopeFactory scopeFactory)
    {
        Endpoint endpoint = context.GetEndpoint();
        string policy = endpoint?.Metadata.GetMetadata<RequirePermissionAttribute>()?.Policy;
        if (
            policy
            is not (
                Prefix + "zones:read"
                or Prefix + "zones:write"
                or Prefix + "users:read"
                or Prefix + "users:write"
                or Prefix + "roles:write"
                or Prefix + "backup:read"
                or Prefix + "backup:write"
                or Prefix + "dhcpscopes:read"
                or Prefix + "dhcpscopes:write"
            )
        )
        {
            await next(context);
            return;
        }

        UserEntity user = null;
        if (context.User.GetUserId() is Guid userId)
        {
            // A new scope defaults to the primary. Keep the request's database context unresolved
            // until StorageReadIntentMiddleware chooses where to read the actual zone data.
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            user = await scope
                .ServiceProvider.GetRequiredService<IUserRepository>()
                .GetByIdAsync(userId, context.RequestAborted);
        }
        if (user is null || user.IsDisabled)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        UserZoneAccess access = new(user.AllowedZoneIds);
        context.Features.Set(access);
        if (
            access.AllowedZoneIds is not null
            && !await CanAccessAsync(context, endpoint, policy, access)
        )
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await next(context);
    }

    private static async Task<bool> CanAccessAsync(
        HttpContext context,
        Endpoint endpoint,
        string policy,
        UserZoneAccess access
    )
    {
        // These endpoints return redacted references or validate the zone ID in the body.
        if (
            policy
            is Prefix + "users:read"
                or Prefix + "dhcpscopes:read"
                or Prefix + "dhcpscopes:write"
        )
            return true;

        // Account and role writes can delegate access to unrestricted accounts. Backups span
        // the entire server. Neither operation can be confined to a set of zones.
        if (policy is not (Prefix + "zones:read" or Prefix + "zones:write"))
            return false;

        ControllerActionDescriptor action =
            endpoint.Metadata.GetMetadata<ControllerActionDescriptor>();
        Type controller = action?.ControllerTypeInfo.AsType();
        bool zoneAction = controller == typeof(ZonesController);
        if (zoneAction && action.MethodInfo.Name == nameof(ZonesController.List))
            return true;
        if (
            !zoneAction
            && controller != typeof(RecordsController)
            && controller != typeof(DnssecKeysController)
        )
            return false;

        // A nested route's id identifies the record or key, never the grant's parent.
        string key = zoneAction ? "id" : "zoneId";
        if (!Guid.TryParse(context.Request.RouteValues[key]?.ToString(), out Guid zoneId))
            return false;
        if (!access.Allows(zoneId))
            throw new NotFoundException("Zone", zoneId.ToString());

        if (policy == Prefix + "zones:write")
        {
            // Catalog records provision and remove other zones. Even an edit to an individual
            // PTR can affect authorities outside this grant. Writes always use the primary.
            ZoneEntity zone =
                await context
                    .RequestServices.GetRequiredService<IZoneRepository>()
                    .GetByIdAsync(zoneId, context.RequestAborted)
                ?? throw new NotFoundException("Zone", zoneId.ToString());
            if (zone.Type is ZoneTypeEnum.Catalog or ZoneTypeEnum.SecondaryCatalog)
                return false;
        }

        return !zoneAction
            || action.MethodInfo.Name
                is not (
                    nameof(ZonesController.JoinCatalog)
                    or nameof(ZonesController.LeaveCatalog)
                    or nameof(ZonesController.ReconcilePtr)
                );
    }
}
