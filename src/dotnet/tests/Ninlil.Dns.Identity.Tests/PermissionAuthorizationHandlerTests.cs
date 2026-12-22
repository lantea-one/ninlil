using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Ninlil.Dns.Identity;
using Ninlil.Dns.Identity.Authorization;

// Define our namespace.
namespace Ninlil.Dns.Identity.Tests;

/// <summary>
///     This class tests <see cref="PermissionAuthorizationHandler" /> directly, with an
///     in-memory <see cref="ClaimsPrincipal" /> per case: an exact permission, a different one,
///     the wildcard, and none.
/// </summary>
public class PermissionAuthorizationHandlerTests
{
    private static async Task<bool> EvaluateAsync(ClaimsPrincipal user, string requiredPermission)
    {
        PermissionRequirement requirement = new(requiredPermission);
        AuthorizationHandlerContext context = new([requirement], user, null);

        PermissionAuthorizationHandler handler = new();
        await handler.HandleAsync(context);

        return context.HasSucceeded;
    }

    private static ClaimsPrincipal MakeUser(params string[] permissions)
    {
        ClaimsIdentity identity = new("Test");
        foreach (string permission in permissions)
            identity.AddClaim(new Claim(NinlilDnsClaimTypes.Permission, permission));

        return new ClaimsPrincipal(identity);
    }

    /// <summary>
    ///     Accepts a principal with the exact write permission requested by authorization.
    /// </summary>
    [Fact]
    public async Task SucceedsWhenTheCallerHoldsTheExactPermission()
    {
        ClaimsPrincipal user = MakeUser("zones:write");

        Assert.True(await EvaluateAsync(user, "zones:write"));
    }

    /// <summary>
    ///     Keeps a read permission from satisfying the write requirement for the same resource.
    /// </summary>
    [Fact]
    public async Task FailsWhenTheCallerHoldsADifferentPermission()
    {
        ClaimsPrincipal user = MakeUser("zones:read");

        Assert.False(await EvaluateAsync(user, "zones:write"));
    }

    /// <summary>
    ///     Authorizes actions from separate resource groups when the principal has the wildcard
    ///     permission.
    /// </summary>
    [Fact]
    public async Task SucceedsWhenTheCallerHoldsTheWildcardPermission()
    {
        ClaimsPrincipal user = MakeUser(PermissionAuthorizationHandler.WildcardPermission);

        Assert.True(await EvaluateAsync(user, "zones:write"));
        Assert.True(await EvaluateAsync(user, "roles:delete"));
    }

    /// <summary>
    ///     Denies the permission requirement when the principal contributes no permission claims.
    /// </summary>
    [Fact]
    public async Task FailsWhenTheCallerHoldsNoPermissionsAtAll()
    {
        ClaimsPrincipal user = MakeUser();

        Assert.False(await EvaluateAsync(user, "zones:write"));
    }
}
