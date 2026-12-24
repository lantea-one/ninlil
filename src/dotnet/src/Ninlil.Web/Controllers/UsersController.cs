using System.Net.Mail;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Identity.Ldap;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Identity.Token;
using Ninlil.Dns.Server.Cluster.Options;
using Ninlil.Dns.Server.Core.ClusterSync;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Web.Examples.Users;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Routing;
using Ninlil.Web.Services;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     This controller manages user accounts: creating, updating and deleting them, and granting
///     or revoking the roles and direct permissions that decide what an account can do. The
///     administrative actions need <c>users:read</c> or <c>users:write</c>.
///     <para>
///         <b>The self-service actions need only a signed-in caller.</b> <see cref="GetMine" />
///         and <see cref="PatchMine" /> serve the admin console's Profile page and expose only
///         <see cref="UserEntity.DisplayName" />, <see cref="UserEntity.PhoneNumber" /> and a
///         read-only <see cref="UserEntity.Email" />, never roles, permissions or lockout state.
///         <see cref="ChangeMyPassword" /> and <see cref="ChangeMyEmail" /> also require the
///         current password, because a bearer token proves who is signed in now, not that the
///         caller knows the account's password. The address receives password-reset links and
///         e-mailed two-factor codes, so redirecting it is as sensitive as a password change.
///         <see cref="ResetPassword" /> is the administrator's counterpart for an account that
///         cannot supply its current password, and needs <c>users:write</c>.
///     </para>
/// </summary>
/// <param name="userManager">Creates, updates and deletes user accounts.</param>
/// <param name="roleManager">
///     Reads a role's permissions, so <see cref="AddToRole" /> can refuse a role that carries
///     permissions the caller does not hold.
/// </param>
/// <param name="jwtTokenService">
///     Revokes the account's refresh tokens when its password changes (see
///     <see cref="ChangeMyPassword" /> and <see cref="ResetPassword" />).
/// </param>
/// <param name="userRepository">
///     Lists user accounts; <see cref="UserManager{TUser}.Users" /> is unavailable because
///     <c>NinlilDnsUserStore</c> does not implement <c>IQueryableUserStore</c>.
/// </param>
/// <param name="zoneRepository">Validates the zone IDs an administrator assigns to an account.</param>
/// <param name="emailOptions">
///     The current SMTP settings, read on every reset request so the "is SMTP configured" check
///     reflects the latest <c>SmtpSettingsController.Patch</c>.
/// </param>
/// <param name="passwordResetLinkSender">
///     Builds and sends the reset-link e-mail. <c>AuthController.ForgotPassword</c> uses it too,
///     so both flows send the same message.
/// </param>
/// <param name="eventPublisher">
///     Publishes a <see cref="UserAccountChangedEvent" /> on every change, which
///     <c>UserClusterSyncEventSubscriber</c> in <c>Ninlil.Dns.Server.ClusterSync</c> replicates
///     to the other cluster nodes.
/// </param>
/// <param name="usernameUniquenessChecker">
///     The best-effort, cluster-wide username check that <see cref="Create" /> consults (see
///     <see cref="IClusterUsernameUniquenessChecker" />).
/// </param>
/// <param name="clusterOptions">
///     Supplies this node's cluster node id, stamped onto
///     <see cref="AuditableEntityBase.OriginatingNodeId" /> on every local change so the account
///     shows which node changed it last and cluster sync can break a last-write-wins tie.
/// </param>
/// <param name="identityOptions">
///     Supplies the live password policy an auto-generated password has to meet.
/// </param>
/// <param name="emailChangeOptions">
///     Supplies the live <see cref="EmailChangeOptions.RequireConfirmation" /> that
///     <see cref="ChangeMyEmail" /> follows and <see cref="GetMine" /> reports.
/// </param>
/// <param name="emailChangeLinkSender">
///     Builds and sends the confirmation link and the notice to the old address for
///     <see cref="ChangeMyEmail" />. <c>AuthController.ConfirmEmailChange</c> uses it for the notice.
/// </param>
/// <param name="passwordAttemptLimiter">
///     Limits wrong current passwords per account for <see cref="ChangeMyPassword" /> and
///     <see cref="ChangeMyEmail" /> (see <see cref="CurrentPasswordAttemptLimiter" />).
/// </param>
/// <param name="logger">Logs a notice to the old address that could not be delivered.</param>
[ApiController]
[Route("api/users")]
public class UsersController(
    UserManager<UserEntity> userManager,
    RoleManager<RoleEntity> roleManager,
    IJwtTokenService jwtTokenService,
    IUserRepository userRepository,
    IZoneRepository zoneRepository,
    IOptionsMonitor<EmailSenderOptions> emailOptions,
    PasswordResetLinkSender passwordResetLinkSender,
    IDnsServerEventPublisher eventPublisher,
    IClusterUsernameUniquenessChecker usernameUniquenessChecker,
    IOptionsMonitor<ClusterOptions> clusterOptions,
    IOptionsMonitor<IdentityOptions> identityOptions,
    IOptionsMonitor<EmailChangeOptions> emailChangeOptions,
    EmailChangeLinkSender emailChangeLinkSender,
    CurrentPasswordAttemptLimiter passwordAttemptLimiter,
    ILogger<UsersController> logger
) : ControllerBase
{
    /// <summary>
    ///     This action lists user accounts, one page at a time, with their roles and direct
    ///     permissions. Requires <c>users:read</c>.
    /// </summary>
    [HttpGet]
    [ReadFromReplica]
    [RequirePermission("users:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(UserSummaryPagedResultExample))]
    public async Task<ActionResult<PagedResult<UserSummary>>> List(
        [FromQuery] PaginationQuery pagination,
        CancellationToken stoppingToken
    )
    {
        (int skip, int take) = (pagination ?? new PaginationQuery()).Normalize();

        IReadOnlyList<UserEntity> users = await userRepository.SearchAsync(
            skip,
            take,
            stoppingToken
        );
        int totalCount = await userRepository.CountAsync(stoppingToken);

        List<UserSummary> summaries = [];
        foreach (UserEntity user in users)
            summaries.Add(await ToSummaryAsync(user));

        return Ok(new PagedResult<UserSummary>(summaries, skip, take, totalCount));
    }

    /// <summary>
    ///     This action returns one user account. Returns 404 for an unknown id. Requires
    ///     <c>users:read</c>.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ReadFromReplica]
    [RequirePermission("users:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(UserSummaryExample))]
    public async Task<ActionResult<UserSummary>> Get(Guid id)
    {
        UserEntity user = await userManager.FindByIdAsync(id.ToString());
        if (user is null)
            throw new NotFoundException("User", id.ToString());

        return Ok(await ToSummaryAsync(user));
    }

    /// <summary>
    ///     This action creates a user account. It first asks every reachable, healthy cluster peer
    ///     whether the username exists there and returns 409 if one does; an unreachable peer is
    ///     skipped, so user management never blocks on one node being down. A collision that only
    ///     shows up later (after a network partition) is resolved when the nodes resync, by the
    ///     cluster user sync's last-write-wins handling. Returns 400 when the username, e-mail
    ///     address, password or zone grants fail validation. Requires <c>users:write</c>.
    ///     Supplying <c>allowedZoneIds</c> also requires <c>zones:read</c>.
    /// </summary>
    [HttpPost]
    [RequirePermission("users:write")]
    [SwaggerRequestExample(typeof(CreateUserRequest), typeof(CreateUserRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status201Created, typeof(UserSummaryExample))]
    public async Task<ActionResult<UserSummary>> Create(
        CreateUserRequest request,
        CancellationToken stoppingToken
    )
    {
        string normalizedUserName = request.UserName?.ToUpperInvariant();

        if (
            !string.IsNullOrEmpty(normalizedUserName)
            && await usernameUniquenessChecker.ExistsOnAnyHealthyPeerAsync(
                normalizedUserName,
                stoppingToken
            )
        )
            throw new ConflictException(
                $"The username '{request.UserName}' already exists on another cluster node."
            );

        UserEntity user = new()
        {
            Id = Guid.NewGuid(),
            UserName = request.UserName,
            Email = request.Email,
            DisplayName = request.DisplayName,
            OriginatingNodeId = clusterOptions.CurrentValue.NodeId,
        };

        if (await ApplyZoneScopeAsync(user, request, stoppingToken) is ObjectResult refusal)
            return refusal;

        IdentityResult result = await userManager.CreateAsync(user, request.Password);
        result.ThrowIfFailed();

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        return CreatedAtAction(nameof(Get), new { id = user.Id }, await ToSummaryAsync(user));
    }

    /// <summary>
    ///     This action updates an account's display name, e-mail address and disabled flag. A
    ///     disabled account cannot sign in or refresh its session, and its access tokens already
    ///     issued are refused from the next request on. Passwords are changed through
    ///     <see cref="ResetPassword" /> or <see cref="ChangeMyPassword" />. Requires
    ///     <c>users:write</c>. Supplying <c>allowedZoneIds</c> also requires <c>zones:read</c>.
    ///     Omitting it preserves the current scope. Null grants all zones and an empty array grants none.
    /// </summary>
    [HttpPut("{id:guid}")]
    [RequirePermission("users:write")]
    [SwaggerRequestExample(typeof(UpdateUserRequest), typeof(UpdateUserRequestExample))]
    public async Task<IActionResult> Update(
        Guid id,
        UpdateUserRequest request,
        CancellationToken stoppingToken
    )
    {
        UserEntity user = await userManager.FindByIdAsync(id.ToString());
        if (user is null)
            throw new NotFoundException("User", id.ToString());

        if (await ApplyZoneScopeAsync(user, request, stoppingToken) is ObjectResult refusal)
            return refusal;

        user.DisplayName = request.DisplayName;
        user.Email = request.Email;
        user.IsDisabled = request.IsDisabled;
        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;

        IdentityResult result = await userManager.UpdateAsync(user);
        result.ThrowIfFailed();

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        return NoContent();
    }

    /// <summary>
    ///     This action deletes a user account. Requires <c>users:write</c>.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [RequirePermission("users:write")]
    public async Task<IActionResult> Delete(Guid id)
    {
        UserEntity user = await userManager.FindByIdAsync(id.ToString());
        if (user is null)
            throw new NotFoundException("User", id.ToString());

        await userManager.DeleteAsync(user);

        eventPublisher.Publish(
            new UserAccountChangedEvent(DateTimeOffset.UtcNow, id, IsDeleted: true)
        );

        return NoContent();
    }

    /// <summary>
    ///     This action adds a user to a role, by role name. Returns 400 when the role does not
    ///     exist or the user already holds it. Requires <c>users:write</c>, and the caller must
    ///     hold every permission the role carries (a role holding <c>*</c> needs a <c>*</c>
    ///     holder); otherwise this returns 403 naming the missing permissions.
    /// </summary>
    [HttpPost("{id:guid}/roles")]
    [RequirePermission("users:write")]
    [SwaggerRequestExample(
        typeof(UserRoleAssignmentRequest),
        typeof(UserRoleAssignmentRequestExample)
    )]
    public async Task<IActionResult> AddToRole(Guid id, UserRoleAssignmentRequest request)
    {
        UserEntity user = await userManager.FindByIdAsync(id.ToString());
        if (user is null)
            throw new NotFoundException("User", id.ToString());

        RoleEntity role = await roleManager.FindByNameAsync(request.RoleName);
        if (role is not null)
        {
            IList<Claim> roleClaims = await roleManager.GetClaimsAsync(role);
            ObjectResult refusal = this.RefuseUnheldPermissions(
                roleClaims
                    .Where(claim => claim.Type == NinlilDnsClaimTypes.Permission)
                    .Select(claim => claim.Value)
            );
            if (refusal is not null)
                return refusal;
        }

        IdentityResult result = await userManager.AddToRoleAsync(user, request.RoleName);
        result.ThrowIfFailed();

        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
        await userManager.UpdateAsync(user);

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        return NoContent();
    }

    /// <summary>
    ///     This action removes a user from a role. Requires <c>users:write</c>.
    /// </summary>
    [HttpDelete("{id:guid}/roles/{roleName}")]
    [RequirePermission("users:write")]
    public async Task<IActionResult> RemoveFromRole(Guid id, string roleName)
    {
        UserEntity user = await userManager.FindByIdAsync(id.ToString());
        if (user is null)
            throw new NotFoundException("User", id.ToString());

        await userManager.RemoveFromRoleAsync(user, roleName);

        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
        await userManager.UpdateAsync(user);

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        return NoContent();
    }

    /// <summary>
    ///     This action grants a user a permission directly, independent of their roles. The
    ///     permission string is not checked against <c>GET /api/permissions</c>. Requires
    ///     <c>users:write</c>, and the caller must hold the permission it grants (only a holder of
    ///     <c>*</c> can grant <c>*</c>); otherwise this returns 403 naming the missing permission.
    /// </summary>
    [HttpPost("{id:guid}/permissions")]
    [RequirePermission("users:write")]
    [SwaggerRequestExample(typeof(UserPermissionRequest), typeof(UserPermissionRequestExample))]
    public async Task<IActionResult> AddPermission(Guid id, UserPermissionRequest request)
    {
        UserEntity user = await userManager.FindByIdAsync(id.ToString());
        if (user is null)
            throw new NotFoundException("User", id.ToString());

        ObjectResult refusal = this.RefuseUnheldPermissions([request.Permission]);
        if (refusal is not null)
            return refusal;

        await userManager.AddClaimAsync(
            user,
            new Claim(NinlilDnsClaimTypes.Permission, request.Permission)
        );

        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
        await userManager.UpdateAsync(user);

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        return NoContent();
    }

    /// <summary>
    ///     This action revokes a permission granted to a user directly. Permissions that come from
    ///     the user's roles are unaffected. Requires <c>users:write</c>.
    /// </summary>
    [HttpDelete("{id:guid}/permissions")]
    [RequirePermission("users:write")]
    [SwaggerRequestExample(typeof(UserPermissionRequest), typeof(UserPermissionRequestExample))]
    public async Task<IActionResult> RemovePermission(Guid id, UserPermissionRequest request)
    {
        UserEntity user = await userManager.FindByIdAsync(id.ToString());
        if (user is null)
            throw new NotFoundException("User", id.ToString());

        await userManager.RemoveClaimAsync(
            user,
            new Claim(NinlilDnsClaimTypes.Permission, request.Permission)
        );

        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
        await userManager.UpdateAsync(user);

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        return NoContent();
    }

    /// <summary>
    ///     This action returns the caller's profile: display name, phone number, read-only e-mail
    ///     address and whether changing that address needs a confirmation. Requires only a
    ///     signed-in caller.
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(UserProfileDetailExample))]
    public async Task<ActionResult<UserProfileDetail>> GetMine()
    {
        UserEntity user = await GetCurrentUserAsync();
        if (user is null)
            return Unauthorized();

        return Ok(ToProfileDetail(user));
    }

    /// <summary>
    ///     This action updates the caller's display name and phone number as an RFC 7396 merge
    ///     patch: an absent field is unchanged, a JSON <c>null</c> clears it, and a string sets it.
    ///     An <c>email</c> field is ignored: the address changes only through
    ///     <see cref="ChangeMyEmail" />. Requires only a signed-in caller.
    /// </summary>
    [HttpPatch("me")]
    [Authorize]
    [SwaggerRequestExample(typeof(JsonElement), typeof(UserProfilePatchRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(UserProfileDetailExample))]
    public async Task<ActionResult<UserProfileDetail>> PatchMine([FromBody] JsonElement patch)
    {
        UserEntity user = await GetCurrentUserAsync();
        if (user is null)
            return Unauthorized();

        if (patch.TryGetMergePatchField("displayName", out JsonElement displayNameElement))
            user.DisplayName =
                displayNameElement.ValueKind == JsonValueKind.Null
                    ? null
                    : displayNameElement.GetString();

        if (patch.TryGetMergePatchField("phoneNumber", out JsonElement phoneNumberElement))
            user.PhoneNumber =
                phoneNumberElement.ValueKind == JsonValueKind.Null
                    ? null
                    : phoneNumberElement.GetString();

        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;

        IdentityResult result = await userManager.UpdateAsync(user);
        result.ThrowIfFailed();

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        return Ok(ToProfileDetail(user));
    }

    /// <summary>
    ///     This action changes the caller's password. It requires the current password; a wrong one
    ///     returns 400 with Identity's <c>PasswordMismatch</c> error. Wrong passwords are counted
    ///     per account, together with those of the e-mail change: once 5 have been submitted within
    ///     15 minutes, this returns 429 with a <c>Retry-After</c> header, even for the correct
    ///     password, until the window ends. A successful change replaces
    ///     the account's security stamp and revokes every refresh token of the account, including
    ///     the caller's own session: every access token issued before the change, the caller's
    ///     included, answers 401 on its next request, and the caller signs in again with the new
    ///     password. Requires only a signed-in caller.
    /// </summary>
    [HttpPost("me/change-password")]
    [Authorize]
    [SwaggerRequestExample(typeof(ChangePasswordRequest), typeof(ChangePasswordRequestExample))]
    public async Task<IActionResult> ChangeMyPassword(
        ChangePasswordRequest request,
        CancellationToken stoppingToken
    )
    {
        UserEntity user = await GetCurrentUserAsync();
        if (user is null)
            return Unauthorized();

        if (user.ExternalIdentityProvider == LdapSignInService.ProviderName)
            throw new ValidationException("Change this account’s password in the directory.");

        IActionResult refused = await CheckCurrentPasswordAsync(user, request.CurrentPassword);
        if (refused is not null)
            return refused;

        IdentityResult result = await userManager.ChangePasswordAsync(
            user,
            request.CurrentPassword,
            request.NewPassword
        );
        result.ThrowIfFailed();

        await jwtTokenService.RevokeAllRefreshTokensAsync(user.Id, stoppingToken);

        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
        await userManager.UpdateAsync(user);

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        return NoContent();
    }

    /// <summary>
    ///     This method checks the current password a self-service action asks for. It returns
    ///     <see langword="null" /> when the password is right, a 429 result while the account has
    ///     used up its budget of wrong passwords, and throws a 400
    ///     <see cref="ValidationException" /> with Identity's <c>PasswordMismatch</c> error for a
    ///     wrong password.
    /// </summary>
    /// <remarks>
    ///     The budget is per account and not Identity lockout: a wrong password at sign-in does
    ///     not lock an account either, so a stranger can never lock anyone out. This check is
    ///     reachable only with a valid access token, and without a limit that token could guess
    ///     the password endlessly. The blocked check comes first, so the correct password is
    ///     refused too until the window ends.
    /// </remarks>
    private async Task<IActionResult> CheckCurrentPasswordAsync(UserEntity user, string password)
    {
        if (passwordAttemptLimiter.IsBlocked(user.Id, out TimeSpan retryAfter))
            return TwoFactorCodeAttemptLimiter.TooManyRequests(
                this,
                retryAfter,
                "Too many wrong passwords",
                "Too many wrong current passwords."
            );

        if (await userManager.CheckPasswordAsync(user, password))
        {
            passwordAttemptLimiter.RecordSuccess(user.Id);
            return null;
        }

        passwordAttemptLimiter.RecordFailure(user.Id);
        IdentityResult.Failed(userManager.ErrorDescriber.PasswordMismatch()).ThrowIfFailed();
        return null;
    }

    /// <summary>
    ///     This action changes the caller's own e-mail address. It requires the current password; a
    ///     wrong one returns 400 with Identity's <c>PasswordMismatch</c> error. Wrong passwords are
    ///     counted per account, together with those of the password change: once 5 have been
    ///     submitted within 15 minutes, this returns 429 with a <c>Retry-After</c> header, even
    ///     for the correct password, until the window ends. An invalid address
    ///     or one another account uses returns 400 with Identity's error. Requires only a
    ///     signed-in caller.
    /// </summary>
    /// <remarks>
    ///     - **Confirmation required** (the default for <c>Identity:EmailChange:RequireConfirmation</c>).
    ///       Set up SMTP and the public base URL first. If either is missing, the response is 400.
    ///       The server e-mails a link to the new address and returns 202 with
    ///       <c>confirmationSent</c> set to true. The address changes and becomes confirmed when
    ///       the user submits the link to <see cref="AuthController.ConfirmEmailChange" />.
    ///     - **Confirmation disabled**. The address changes immediately and the response is 200
    ///       with the profile. The account keeps its confirmation state, as with
    ///       <see cref="Update" />. Check the spelling because only confirmed addresses receive
    ///       two-factor codes.
    ///
    ///     Changing the address replaces the security stamp and revokes all refresh tokens.
    ///     Every session must sign in again. If SMTP is configured, the old address gets a notice.
    /// </remarks>
    [HttpPost("me/email")]
    [Authorize]
    [SwaggerRequestExample(typeof(ChangeEmailRequest), typeof(ChangeEmailRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(UserProfileDetailExample))]
    [SwaggerResponseExample(StatusCodes.Status202Accepted, typeof(ChangeEmailPendingResultExample))]
    [ProducesResponseType<UserProfileDetail>(StatusCodes.Status200OK)]
    [ProducesResponseType<ChangeEmailPendingResult>(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> ChangeMyEmail(
        ChangeEmailRequest request,
        CancellationToken stoppingToken
    )
    {
        UserEntity user = await GetCurrentUserAsync();
        if (user is null)
            return Unauthorized();

        // The password check comes first, so a stolen access token alone cannot learn which
        // addresses are taken or trigger an e-mail.
        IActionResult refused = await CheckCurrentPasswordAsync(user, request.CurrentPassword);
        if (refused is not null)
            return refused;

        string newEmail = request.NewEmail?.Trim();
        await ValidateNewEmailAsync(user, newEmail);

        string oldEmail = user.Email;
        bool smtpConfigured = !string.IsNullOrWhiteSpace(emailOptions.CurrentValue.SmtpHost);

        if (emailChangeOptions.CurrentValue.RequireConfirmation)
        {
            // A clear message here beats the raw exception SmtpClient.ConnectAsync would throw.
            if (!smtpConfigured)
                throw new ValidationException(
                    "SMTP is not configured, so the confirmation link for the new e-mail "
                        + "address cannot be sent. Ask an administrator to configure SMTP, or to "
                        + "change the address for you."
                );

            // Throws a ValidationException naming the setting when no public base URL is set.
            string confirmationUrl = await emailChangeLinkSender.CreateConfirmationLinkAsync(
                user,
                newEmail
            );
            await emailChangeLinkSender.SendConfirmationAsync(
                newEmail,
                confirmationUrl,
                stoppingToken
            );

            return Accepted(new ChangeEmailPendingResult(true));
        }

        // Assigning the property, as Update does, keeps EmailConfirmed as it is; SetEmailAsync
        // would reset it. The two paths that skip confirmation therefore behave alike.
        user.Email = newEmail;
        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
        IdentityResult result = await userManager.UpdateAsync(user);
        result.ThrowIfFailed();

        // The address receives reset links and two-factor codes, so every session ends.
        (await userManager.UpdateSecurityStampAsync(user)).ThrowIfFailed();
        await jwtTokenService.RevokeAllRefreshTokensAsync(user.Id, stoppingToken);

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        // The change has happened and cannot be undone by a failing mail server, so a failed
        // notice is logged and not returned.
        if (!string.IsNullOrWhiteSpace(oldEmail) && smtpConfigured)
        {
            try
            {
                await emailChangeLinkSender.SendChangedNoticeAsync(
                    oldEmail,
                    newEmail,
                    stoppingToken
                );
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(
                    exception,
                    "The e-mail change notice for account {UserId} was not delivered.",
                    user.Id
                );
            }
        }

        return Ok(ToProfileDetail(user));
    }

    /// <summary>
    ///     This action resets an account's password for an administrator, for an account that
    ///     cannot supply its current password as <see cref="ChangeMyPassword" /> requires.
    ///     <c>AdminResetPasswordRequest.mode</c> picks one of two modes (see
    ///     <see cref="AdminPasswordResetMode" />). Requires <c>users:write</c>.
    /// </summary>
    /// <remarks>
    ///     - <c>AutoGenerate</c> sets a strong password immediately through an Identity reset
    ///       token. Identity validates and hashes it. Only this response contains the password.
    ///       The reset replaces the security stamp and revokes all refresh tokens. Existing
    ///       access tokens receive 401 on their next request.
    ///     - <c>EmailLink</c> sends a link to the console's password reset page. The page submits
    ///       the Base64Url-encoded Identity reset token to <see cref="AuthController.ResetPassword" />
    ///       in a <see cref="ConfirmPasswordResetRequest" />. The account needs an e-mail address.
    ///       Configure SMTP and the public base URL at <c>/api/smtp-settings</c>. A missing
    ///       prerequisite returns 400.
    /// </remarks>
    [HttpPost("{id:guid}/reset-password")]
    [RequirePermission("users:write")]
    [SwaggerRequestExample(
        typeof(AdminResetPasswordRequest),
        typeof(AdminResetPasswordRequestExample)
    )]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(AdminResetPasswordResultExample))]
    public async Task<ActionResult<AdminResetPasswordResult>> ResetPassword(
        Guid id,
        AdminResetPasswordRequest request,
        CancellationToken stoppingToken
    )
    {
        UserEntity user = await userManager.FindByIdAsync(id.ToString());
        if (user is null)
            throw new NotFoundException("User", id.ToString());

        if (user.ExternalIdentityProvider == LdapSignInService.ProviderName)
            throw new ValidationException("Change this account’s password in the directory.");

        if (request.Mode == AdminPasswordResetMode.AutoGenerate)
        {
            string newPassword = PasswordGenerator.GenerateStrongRandomPassword(
                identityOptions.CurrentValue.Password
            );

            string resetToken = await userManager.GeneratePasswordResetTokenAsync(user);
            IdentityResult result = await userManager.ResetPasswordAsync(
                user,
                resetToken,
                newPassword
            );
            result.ThrowIfFailed();

            await jwtTokenService.RevokeAllRefreshTokensAsync(user.Id, stoppingToken);

            user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
            await userManager.UpdateAsync(user);

            eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

            return Ok(new AdminResetPasswordResult(request.Mode, newPassword));
        }

        // AdminPasswordResetMode.EmailLink from here down.
        if (string.IsNullOrWhiteSpace(user.Email))
            throw new ValidationException(
                "This account has no e-mail address to send a reset link to."
            );

        // A clear message here beats the raw exception SmtpClient.ConnectAsync would throw. An
        // unconfigured SMTP server is the normal state of a fresh homelab install.
        if (string.IsNullOrWhiteSpace(emailOptions.CurrentValue.SmtpHost))
            throw new ValidationException(
                "SMTP is not configured. Configure SMTP settings before using the emailed "
                    + "reset-link delivery mode, or use the auto-generated-password delivery "
                    + "mode instead."
            );

        // Throws a ValidationException naming the setting when no public base URL is configured.
        await passwordResetLinkSender.SendAsync(user, stoppingToken);

        return Ok(new AdminResetPasswordResult(request.Mode, null));
    }

    /// <summary>
    ///     This method checks that <paramref name="newEmail" /> is a valid address that no account
    ///     uses, with the errors Identity's own validation reports (<c>InvalidEmail</c>,
    ///     <c>DuplicateEmail</c>). The confirmation path needs the check before it sends anything;
    ///     the immediate path repeats it inside <see cref="UserManager{TUser}.UpdateAsync" />.
    ///     An address equal to the caller's current one counts as taken, because a link for it
    ///     would change nothing.
    /// </summary>
    private async Task ValidateNewEmailAsync(UserEntity user, string newEmail)
    {
        if (
            string.IsNullOrWhiteSpace(newEmail)
            || !MailAddress.TryCreate(newEmail, out MailAddress parsed)
            || parsed.Address != newEmail
        )
            IdentityResult
                .Failed(userManager.ErrorDescriber.InvalidEmail(newEmail))
                .ThrowIfFailed();

        UserEntity owner = await userManager.FindByEmailAsync(newEmail);
        if (owner is not null)
            IdentityResult
                .Failed(userManager.ErrorDescriber.DuplicateEmail(newEmail))
                .ThrowIfFailed();
    }

    /// <summary>
    ///     This method builds <see cref="UserProfileDetail" /> for <paramref name="user" />.
    /// </summary>
    private UserProfileDetail ToProfileDetail(UserEntity user) =>
        new(
            user.Id,
            user.UserName,
            user.Email,
            user.DisplayName,
            user.PhoneNumber,
            emailChangeOptions.CurrentValue.RequireConfirmation
        );

    /// <summary>
    ///     This method loads the signed-in caller's <see cref="UserEntity" />, or returns
    ///     <see langword="null" /> when there is none.
    /// </summary>
    private async Task<UserEntity> GetCurrentUserAsync()
    {
        Guid? userId = User.GetUserId();

        return userId is null ? null : await userManager.FindByIdAsync(userId.Value.ToString());
    }

    private async Task<ObjectResult> ApplyZoneScopeAsync(
        UserEntity user,
        UserZoneScopeRequest request,
        CancellationToken stoppingToken
    )
    {
        if (!request.AllowedZoneIdsSpecified)
            return null;
        if (User.GetUnheldPermissions(["zones:read"]).Count > 0)
            return Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Forbidden.",
                detail: "Changing zone grants requires zones:read."
            );

        Guid[] ids = request.AllowedZoneIds;
        if (
            ids is not null
            && (
                ids.Length > 500 || ids.Contains(Guid.Empty) || ids.Distinct().Count() != ids.Length
            )
        )
            throw new ValidationException("Supply up to 500 distinct, nonempty zone IDs.");
        if (user.Id == User.GetUserId())
        {
            bool sameScope = ids is null
                ? user.AllowedZoneIds is null
                : user.AllowedZoneIds is not null && ids.ToHashSet().SetEquals(user.AllowedZoneIds);
            if (!sameScope)
                throw new ValidationException(
                    "Another administrator must change your zone grants."
                );
            return null;
        }
        if (
            ids is { Length: > 0 }
            && await zoneRepository.CountAllowedAsync(ids, stoppingToken) != ids.Length
        )
            throw new ValidationException(
                "Every zone ID in allowedZoneIds must identify an existing zone."
            );

        user.SetAllowedZoneIds(ids);
        return null;
    }

    /// <summary>
    ///     This method converts a user entity to its administrative API summary, with its role
    ///     memberships and its directly granted permissions (not those that come from roles).
    /// </summary>
    private async Task<UserSummary> ToSummaryAsync(UserEntity user)
    {
        IList<string> roles = await userManager.GetRolesAsync(user);
        IList<Claim> claims = await userManager.GetClaimsAsync(user);

        IReadOnlyList<string> directPermissions = claims
            .Where(claim => claim.Type == NinlilDnsClaimTypes.Permission)
            .Select(claim => claim.Value)
            .ToList();

        return new UserSummary(
            user.Id,
            user.UserName,
            user.Email,
            user.DisplayName,
            user.IsDisabled,
            user.TwoFactorEnabled,
            [.. roles],
            directPermissions,
            user.OriginatingNodeId,
            user.ClusterConflictNote,
            user.GetLastModifiedUtc(),
            user.AllowedZoneIds is null
            || (
                HttpContext.Features.Get<UserZoneAccess>() is { AllowedZoneIds: null }
                && User.GetUnheldPermissions(["zones:read"]).Count == 0
            )
                ? user.AllowedZoneIds
                : []
        );
    }
}
