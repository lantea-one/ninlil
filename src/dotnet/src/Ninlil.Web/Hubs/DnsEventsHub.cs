using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Web.Extension;

// Define our namespace.
namespace Ninlil.Web.Hubs;

/// <summary>
///     This hub pushes selected events from the Server.Core event bus
///     (<c>DnsQueryReceivedEvent</c>, <c>DnsQueryAnsweredEvent</c>, <c>DnsZoneChangedEvent</c> and
///     <c>DnsCacheEvictedEvent</c>) to signed-in real-time clients, so the admin console's
///     dashboard shows live query activity without polling. It is push-only:
///     <see cref="DnsEventsHubBroadcaster" /> sends the events, and this class declares no methods
///     for clients to call. <c>Program.cs</c> maps it at <c>/hubs/events</c>.
///     <para>
///         Each event type requires the permission associated with the matching REST resource.
///         Query and cache events use SignalR groups. Zone events also check the recipient's
///         current zone grants when the broadcaster sends each event.
///     </para>
///     <para>
///         Group membership is decided once, when the connection opens, from the permission
///         claims in its access token, the same claims REST requests with that token are checked
///         against. A permission granted or revoked later applies only after the client
///         reconnects with a newer token, so <c>Program.cs</c> maps this hub with
///         <c>CloseOnAuthenticationExpiration</c>: the server closes the connection when its token
///         expires, the client's automatic reconnect presents its current token, and a stale
///         permission never outlives its token.
///     </para>
///     <para>
///         A browser cannot attach an <c>Authorization</c> header to a WebSocket handshake, so
///         the JWT bearer scheme also accepts the token from this hub's connection query string,
///         the usual ASP.NET Core SignalR and JWT pattern.
///     </para>
/// </summary>
/// <param name="authorizationService">Checks the connecting user's permissions.</param>
/// <param name="zoneRecipients">Tracks the connections authorized for the zone feed.</param>
[Authorize]
public sealed class DnsEventsHub(
    IAuthorizationService authorizationService,
    ZoneEventRecipients zoneRecipients
) : Hub
{
    /// <summary>
    ///     This constant contains the permission the live query stream (<c>DnsQueryReceived</c> and
    ///     <c>DnsQueryAnswered</c>) requires, the one <c>QueryLogController</c> and
    ///     <c>ClientActivityController</c> require to read the same queries later.
    /// </summary>
    public const string QueryEventsPermission = "querylog:read";

    /// <summary>
    ///     This constant contains the permission <c>DnsZoneChanged</c> requires, the one
    ///     <c>ZonesController</c> requires to read a zone.
    /// </summary>
    public const string ZoneEventsPermission = "zones:read";

    /// <summary>
    ///     This constant contains the permission <c>DnsCacheEvicted</c> requires. No endpoint
    ///     reports evictions, so it uses the permission guarding the recursive resolver's settings
    ///     (<c>RecursiveSettingsController</c>), cache size included, which also guards
    ///     <c>DnsCacheController</c>.
    /// </summary>
    public const string CacheEventsPermission = "recursivesettings:read";

    /// <summary>
    ///     This property lists the permissions that each have an independent event queue.
    /// </summary>
    public static IReadOnlyList<string> BroadcastPermissions { get; } =
    [QueryEventsPermission, ZoneEventsPermission, CacheEventsPermission];

    /// <summary>
    ///     This method returns the query or cache feed group for the given permission.
    /// </summary>
    /// <param name="permission">The permission, such as <c>querylog:read</c>.</param>
    /// <returns>The group's name.</returns>
    public static string GroupName(string permission) => "permission:" + permission;

    /// <inheritdoc />
    public override async Task OnConnectedAsync()
    {
        // Ask the authorization service rather than reading the claims directly, so the wildcard
        // permission and anything else PermissionAuthorizationHandler honours count here as they do
        // for a REST request.
        Guid? zoneUserId = null;
        foreach (string permission in BroadcastPermissions)
        {
            AuthorizationResult result = await authorizationService.AuthorizeAsync(
                Context.User,
                PermissionPolicyProvider.PolicyPrefix + permission
            );

            if (!result.Succeeded)
                continue;

            if (permission == ZoneEventsPermission)
            {
                zoneUserId = Context.User.GetUserId();
            }
            else
            {
                await Groups.AddToGroupAsync(
                    Context.ConnectionId,
                    GroupName(permission),
                    Context.ConnectionAborted
                );
            }
        }

        await base.OnConnectedAsync();
        if (zoneUserId is Guid userId)
            zoneRecipients.Register(Context.ConnectionId, userId);
    }

    /// <inheritdoc />
    public override Task OnDisconnectedAsync(Exception exception)
    {
        zoneRecipients.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
