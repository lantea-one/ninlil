using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Net;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Identity.Email;
using Ninlil.Dns.Identity.Extension;
using Ninlil.Dns.Identity.Ldap;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Identity.Token;
using Ninlil.Dns.Server.Cluster.Options;
using Ninlil.Dns.Server.Core.Events;
using Ninlil.Web.Examples.Auth;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Services;
using Swashbuckle.AspNetCore.Filters;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     This controller issues, refreshes and revokes sign-in credentials: a short-lived JSON Web
///     Token access token, a longer-lived opaque refresh token and, for an account with two-factor
///     authentication, the challenge token between the two steps. It also hosts the anonymous
///     password-recovery actions (<see cref="ForgotPassword" /> and <see cref="ResetPassword" />)
///     and the confirmation of a self-service e-mail change (<see cref="ConfirmEmailChange" />),
///     since their callers are not signed in and every <c>UsersController</c> action needs a
///     sign-in. Every action here allows anonymous callers.
///     <para>
///         <see cref="Login" /> and <see cref="TwoFactorLogin" />, the actions an attacker would
///         use to guess a password or code, are rate limited by the
///         <see cref="ServiceCollectionAdminLoginRateLimitingExtension.AuthenticationEndpointPolicyName" />
///         policy. <see cref="ForgotPassword" />, which sends e-mail to any address an anonymous
///         caller names, has its own counter under the same limits
///         (<see cref="ServiceCollectionAdminLoginRateLimitingExtension.PasswordResetEndpointPolicyName" />).
///         <c>AdminLoginRateLimitOptions</c> explains how that limiter differs from the DNS query
///         rate limiter.
///     </para>
///     <para>
///         <b>Two ways to hold a refresh token.</b> A script or API client gets the refresh token
///         in the response body. The browser admin console asks for
///         <c>Cookie</c> delivery instead: the refresh token then
///         travels only in the HttpOnly cookie of <see cref="RefreshTokenCookie" />, which page
///         scripts cannot read, and <see cref="Refresh" /> and <see cref="Logout" /> use that
///         cookie when the request body names no token. A page reload can then renew the session
///         without exposing the refresh token to JavaScript. "Remember me"
///         (<c>LoginRequest.rememberMe</c>) chooses between a persistent session and a
///         browser-session one; see <see cref="SessionEntity.IsPersistent" />.
///     </para>
/// </summary>
/// <param name="ldapSignIn">Authenticates explicit directory sign-ins and reconciles role memberships.</param>
/// <param name="ldapOptions">Checks that directory sign-in remains available during a pending challenge.</param>
/// <param name="userManager">Looks up and validates the account signing in.</param>
/// <param name="signInManager">Checks a submitted password against the lockout policy.</param>
/// <param name="jwtTokenService">Issues, validates and revokes access and refresh tokens.</param>
/// <param name="pendingTwoFactor">Tracks a sign-in that is waiting for its second factor.</param>
/// <param name="attemptLimiter">
///     Limits wrong second-factor codes per user, across every client address, on top of the
///     per-IP rate limit.
/// </param>
/// <param name="emailCodeCooldown">
///     Limits how often <see cref="SendTwoFactorEmailCode" /> can e-mail a code to one user.
/// </param>
/// <param name="passwordResetLinkSender">
///     Builds and sends the reset e-mail for <see cref="ForgotPassword" />. The <c>EmailLink</c>
///     mode of <c>UsersController.ResetPassword</c> uses it too.
/// </param>
/// <param name="emailSender">
///     Delivers the e-mailed second-factor code that <see cref="SendTwoFactorEmailCode" /> sends.
/// </param>
/// <param name="emailOptions">
///     The current SMTP settings, read on every <see cref="ForgotPassword" /> request so the
///     "can a link be sent" check reflects the latest <c>SmtpSettingsController.Patch</c>.
/// </param>
/// <param name="eventPublisher">
///     Publishes a <see cref="UserAccountChangedEvent" /> after <see cref="ResetPassword" />
///     succeeds, as <c>UsersController</c> does for every account change, so cluster sync
///     replicates the new password.
/// </param>
/// <param name="clusterOptions">
///     Supplies this node's cluster node id, which <see cref="ResetPassword" /> stamps onto
///     <see cref="AuditableEntityBase.OriginatingNodeId" />.
/// </param>
/// <param name="emailChangeLinkSender">
///     Sends the notice to the old address after <see cref="ConfirmEmailChange" /> applies a
///     change.
/// </param>
/// <param name="scopeFactory">
///     Creates the service scope <see cref="ForgotPassword" /> sends its e-mail from after the
///     response has gone.
/// </param>
/// <param name="logger">
///     Logs a failed or impossible send in <see cref="ForgotPassword" />, which is never reported
///     to the caller.
/// </param>
[ApiController]
[Route("api/auth")]
public class AuthController(
    UserManager<UserEntity> userManager,
    LdapSignInService ldapSignIn,
    IOptionsMonitor<LdapOptions> ldapOptions,
    SignInManager<UserEntity> signInManager,
    IJwtTokenService jwtTokenService,
    PendingTwoFactorSignInCache pendingTwoFactor,
    TwoFactorCodeAttemptLimiter attemptLimiter,
    TwoFactorEmailCodeCooldown emailCodeCooldown,
    PasswordResetLinkSender passwordResetLinkSender,
    IEmailSender emailSender,
    IOptionsMonitor<EmailSenderOptions> emailOptions,
    IDnsServerEventPublisher eventPublisher,
    IOptionsMonitor<ClusterOptions> clusterOptions,
    EmailChangeLinkSender emailChangeLinkSender,
    IServiceScopeFactory scopeFactory,
    ILogger<AuthController> logger
) : ControllerBase
{
    /// <summary>
    ///     This constant contains the message <see cref="ForgotPassword" /> always returns,
    ///     whatever happened (see that action for why).
    /// </summary>
    private const string ForgotPasswordGenericMessage =
        "If an account exists for that e-mail address, a password reset link has been sent to it.";

    /// <summary>
    ///     This action starts a self-service password reset. Given an e-mail address and no
    ///     sign-in, it sends a reset-link e-mail when a matching account exists, is not disabled,
    ///     has an e-mail address, and SMTP and the public base URL are configured. Allows anonymous
    ///     callers and is rate limited.
    ///     <para>
    ///         <b>The response never varies.</b> It is always 200 with the same message, whichever
    ///         condition failed, including "no account has this address". An administrator using
    ///         <c>POST /api/users/{id}/reset-password</c> may learn whether an account has an
    ///         e-mail address or whether SMTP is configured, but an anonymous caller must not be
    ///         able to tell from the response which addresses have accounts. A delivery failure
    ///         (the SMTP server rejects the message, say) is logged rather than returned as a 500
    ///         for the same reason.
    ///     </para>
    ///     <para>
    ///         <b>Neither does its timing, as far as is practical.</b> The e-mail is sent in the
    ///         background after the response, so a slow SMTP conversation cannot reveal that an
    ///         account exists. Only the account lookup and the token generation run inline.
    ///     </para>
    /// </summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting(
        ServiceCollectionAdminLoginRateLimitingExtension.PasswordResetEndpointPolicyName
    )]
    [SwaggerRequestExample(typeof(ForgotPasswordRequest), typeof(ForgotPasswordRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(ForgotPasswordResultExample))]
    public async Task<ActionResult<ForgotPasswordResult>> ForgotPassword(
        ForgotPasswordRequest request
    )
    {
        UserEntity user = string.IsNullOrWhiteSpace(request.Email)
            ? null
            : await userManager.FindByEmailAsync(request.Email);

        bool canSendLink =
            user is not null
            && !user.IsDisabled
            && user.ExternalIdentityProvider != LdapSignInService.ProviderName
            && !string.IsNullOrWhiteSpace(user.Email)
            && !string.IsNullOrWhiteSpace(emailOptions.CurrentValue.SmtpHost);

        if (canSendLink && !passwordResetLinkSender.IsPublicBaseUrlConfigured)
        {
            // The caller is not told (see the summary); the log is where an administrator finds
            // out why no e-mail arrived.
            logger.LogWarning(
                "A Forgot Password reset link for account {UserId} was not sent: "
                    + PasswordResetLinkSender.PublicBaseUrlNotConfiguredMessage,
                user.Id
            );
            canSendLink = false;
        }

        if (canSendLink)
        {
            try
            {
                string resetUrl = await passwordResetLinkSender.CreateResetLinkAsync(user);

                // Deliberately not awaited: the response must not wait for SMTP (see the summary).
                _ = DeliverResetLinkAsync(user.Id, user.Email, resetUrl);
            }
            catch (Exception exception)
            {
                // A 500 here would only ever happen for an existing account, so it is logged and
                // the response stays the same (see the summary).
                logger.LogWarning(
                    exception,
                    "Failed to build a Forgot Password reset link for account {UserId}.",
                    user.Id
                );
            }
        }

        return Ok(new ForgotPasswordResult(ForgotPasswordGenericMessage));
    }

    /// <summary>
    ///     This method sends a Forgot Password e-mail from a service scope of its own, since it
    ///     runs on after the request (and its scope) has ended. It never throws: a failure is
    ///     logged so an administrator can still find a broken SMTP configuration.
    /// </summary>
    private async Task DeliverResetLinkAsync(Guid userId, string toAddress, string resetUrl)
    {
        try
        {
            await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
            IEmailSender emailSender = scope.ServiceProvider.GetRequiredService<IEmailSender>();

            await PasswordResetLinkSender.SendLinkAsync(
                emailSender,
                toAddress,
                resetUrl,
                CancellationToken.None
            );
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Failed to send a Forgot Password reset link to account {UserId}.",
                userId
            );
        }
    }

    /// <summary>
    ///     This action checks a local password unless useLdap explicitly selects directory sign-in over HTTPS.
    ///     A directory failure returns 401 without falling back to local credentials.
    ///     It returns the tokens of a completed sign-in
    ///     or, for an account with two-factor authentication, a challenge token to submit to
    ///     <see cref="TwoFactorLogin" />. Returns 401 for a wrong password or a disabled or unknown
    ///     account and 423 for an account with lockout enabled and a stored lockout end date in the
    ///     future. Wrong passwords do not lock an account, because that would let anyone who knows
    ///     a username lock it out; the per-address rate limit slows guessing instead. Nothing in
    ///     the API sets a lockout end date, so 423 appears only for a date written to the user
    ///     store directly or by cluster synchronization. Allows anonymous callers and is rate
    ///     limited.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(
        ServiceCollectionAdminLoginRateLimitingExtension.AuthenticationEndpointPolicyName
    )]
    [SwaggerRequestExample(typeof(LoginRequest), typeof(LoginRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(LoginResponseExample))]
    public async Task<ActionResult<LoginResponse>> Login(
        LoginRequest request,
        CancellationToken stoppingToken
    )
    {
        UserEntity user;
        if (request.UseLdap)
        {
            if (!Request.IsHttps)
                return Unauthorized();
            user = await ldapSignIn.AuthenticateAsync(
                request.UserName,
                request.Password,
                stoppingToken
            );
            if (user is null || !await signInManager.CanSignInAsync(user))
                return Unauthorized();
        }
        else
        {
            user = await userManager.FindByNameAsync(request.UserName);
            if (
                user is null
                || user.IsDisabled
                || user.ExternalIdentityProvider == LdapSignInService.ProviderName
            )
                return Unauthorized();

            // lockoutOnFailure stays false: a wrong password must not count toward Identity lockout,
            // or anyone who knows a username could lock that account out. The per-IP login rate limit
            // bounds guessing. An existing lockout is still checked and refused.
            SignInResult result = await signInManager.CheckPasswordSignInAsync(
                user,
                request.Password,
                lockoutOnFailure: false
            );

            if (result.IsLockedOut)
                return StatusCode(StatusCodes.Status423Locked);

            if (!result.Succeeded)
                return Unauthorized();
        }

        // CheckPasswordSignInAsync never sets SignInResult.RequiresTwoFactor; only
        // PasswordSignInAsync does, and that also writes an "Identity.Application" cookie for a
        // scheme this JWT-only API does not register. This checks the same condition
        // SignInManager's protected IsTwoFactorEnabledAsync uses, without that side effect.
        bool requiresTwoFactor =
            await userManager.GetTwoFactorEnabledAsync(user)
            && (await userManager.GetValidTwoFactorProvidersAsync(user)).Count > 0;

        if (requiresTwoFactor)
        {
            string mfaToken = pendingTwoFactor.Create(
                user.Id,
                request.UseLdap ? user.SecurityStamp : null
            );
            return Ok(new LoginResponse(true, mfaToken, null, null, null));
        }

        return Ok(
            await IssueLoginResponseAsync(
                user,
                request.RefreshTokenDelivery,
                request.RememberMe,
                stoppingToken
            )
        );
    }

    /// <summary>
    ///     This action e-mails the account a short-lived verification code during the pending
    ///     second-factor step of a sign-in, for the <c>"Email"</c> provider of
    ///     <see cref="TwoFactorLogin" />. The pending-sign-in token from <see cref="Login" />
    ///     authorizes it (the caller has no session yet) and stays valid, so the code can be
    ///     submitted afterwards. Returns 202 on success; 401 for an unknown, expired or used
    ///     token; 400 when the account has no confirmed e-mail address. Returns 429 with a
    ///     <c>Retry-After</c> header when a code was sent to the account in the last 60 seconds
    ///     (by this action or by <see cref="TwoFactorController.SendEmailCode" />) or when this
    ///     pending sign-in has already asked for 3 codes. Allows anonymous callers and is rate
    ///     limited like the other sign-in actions.
    /// </summary>
    [HttpPost("login/two-factor/email-code")]
    [AllowAnonymous]
    [EnableRateLimiting(
        ServiceCollectionAdminLoginRateLimitingExtension.AuthenticationEndpointPolicyName
    )]
    public async Task<IActionResult> SendTwoFactorEmailCode(
        TwoFactorEmailCodeRequest request,
        CancellationToken stoppingToken
    )
    {
        Guid? userId = pendingTwoFactor.Peek(request.MfaToken);
        if (userId is null)
            return Unauthorized();

        UserEntity user = await userManager.FindByIdAsync(userId.Value.ToString());
        if (user is null || user.IsDisabled)
            return Unauthorized();

        if (!user.EmailConfirmed || string.IsNullOrWhiteSpace(user.Email))
            throw new ValidationException(
                "This account has no confirmed e-mail address to send a code to."
            );

        if (!emailCodeCooldown.TryAcquire(user.Id, request.MfaToken, out TimeSpan retryAfter))
            return TwoFactorCodeAttemptLimiter.TooManyRequests(
                this,
                retryAfter,
                "A code was sent recently",
                "A code was sent recently."
            );

        string code = await userManager.GenerateTwoFactorTokenAsync(
            user,
            TokenOptions.DefaultEmailProvider
        );

        await emailSender.SendAsync(
            user.Email,
            "Your Ninlil sign-in code",
            $"<p>Your verification code is <strong>{code}</strong>. It expires shortly.</p>",
            stoppingToken
        );

        return Accepted();
    }

    /// <summary>
    ///     This action completes a sign-in that <see cref="Login" /> marked as needing a second
    ///     factor, checking an authenticator code, an e-mailed code or a recovery code against the
    ///     pending sign-in's account. A challenge token that reaches the code check is spent
    ///     whether or not the code is right. Returns 401 for an unknown or used challenge token or
    ///     a wrong code. After 5 wrong codes in 15 minutes for the account (counted across all
    ///     client addresses and shared with the two-factor actions of the signed-in account) it
    ///     returns 429 with a <c>Retry-After</c> header, without checking the code and without
    ///     spending the challenge token. Allows anonymous callers and is rate limited per client
    ///     address.
    /// </summary>
    [HttpPost("login/two-factor")]
    [AllowAnonymous]
    [EnableRateLimiting(
        ServiceCollectionAdminLoginRateLimitingExtension.AuthenticationEndpointPolicyName
    )]
    [SwaggerRequestExample(typeof(TwoFactorLoginRequest), typeof(TwoFactorLoginRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(LoginResponseExample))]
    public async Task<ActionResult<LoginResponse>> TwoFactorLogin(
        TwoFactorLoginRequest request,
        CancellationToken stoppingToken
    )
    {
        // Peek first, so a throttled attempt answers 429 without spending the pending sign-in:
        // the user can retry with the same token once the window ends (or within its 5 minutes).
        // Only an attempt that reaches the code check burns the token.
        Guid? pendingUserId = pendingTwoFactor.Peek(request.MfaToken);
        if (pendingUserId is null)
            return Unauthorized();

        if (attemptLimiter.IsBlocked(pendingUserId.Value, out TimeSpan retryAfter))
            return TwoFactorCodeAttemptLimiter.TooManyRequests(this, retryAfter);

        Guid? userId = pendingTwoFactor.Consume(request.MfaToken, out string stamp);
        if (userId is null)
            return Unauthorized();

        UserEntity user = await userManager.FindByIdAsync(userId.Value.ToString());
        if (user is null || user.IsDisabled)
            return Unauthorized();

        // A directory role change rotates the stamp. A pending challenge must not
        // carry authentication across that change or a disabled directory.
        if (
            user.ExternalIdentityProvider == LdapSignInService.ProviderName
            && (
                !Request.IsHttps
                || !ldapOptions.CurrentValue.IsReady()
                || string.IsNullOrEmpty(stamp)
                || stamp != user.SecurityStamp
                || await userManager.IsLockedOutAsync(user)
                || !await signInManager.CanSignInAsync(user)
            )
        )
            return Unauthorized();

        // A recovery code is redeemed (checked and, on success, invalidated in one call). Neither
        // token provider could verify it, because it is not a TOTP or e-mail token.
        if (string.Equals(request.Provider, "RecoveryCode", StringComparison.OrdinalIgnoreCase))
        {
            IdentityResult redeemResult = await userManager.RedeemTwoFactorRecoveryCodeAsync(
                user,
                request.Code
            );
            if (!redeemResult.Succeeded)
            {
                attemptLimiter.RecordFailure(user.Id);
                return Unauthorized();
            }

            attemptLimiter.RecordSuccess(user.Id);

            return Ok(
                await IssueLoginResponseAsync(
                    user,
                    request.RefreshTokenDelivery,
                    request.RememberMe,
                    stoppingToken
                )
            );
        }

        string provider = string.Equals(
            request.Provider,
            "Email",
            StringComparison.OrdinalIgnoreCase
        )
            ? TokenOptions.DefaultEmailProvider
            : TokenOptions.DefaultAuthenticatorProvider;

        bool isCodeValid = await userManager.VerifyTwoFactorTokenAsync(
            user,
            provider,
            request.Code
        );
        if (!isCodeValid)
        {
            attemptLimiter.RecordFailure(user.Id);
            return Unauthorized();
        }

        attemptLimiter.RecordSuccess(user.Id);

        return Ok(
            await IssueLoginResponseAsync(
                user,
                request.RefreshTokenDelivery,
                request.RememberMe,
                stoppingToken
            )
        );
    }

    /// <summary>
    ///     This action exchanges a valid refresh token for a new access and refresh token pair and
    ///     revokes the old refresh token (rotation), so it cannot be reused. The token comes from
    ///     the request body when one is given there, otherwise from the browser's refresh cookie,
    ///     in which case the new refresh token goes back as a cookie rather than in the body. The
    ///     new session keeps the old one's persistent-session choice.
    ///     Returns 401 for an invalid, expired or revoked token or a disabled account. Allows
    ///     anonymous callers.
    ///     <para>
    ///         A failed cookie exchange leaves the cookie alone. Two tabs reloading together both
    ///         send the same cookie; the first rotates it and the second fails. If that failure
    ///         cleared the cookie, its response would erase the new cookie the first tab just got
    ///         and sign both out. Left alone, the second tab retries with the rotated cookie. A
    ///         dead cookie costs only a 401, and <see cref="Logout" /> clears it.
    ///     </para>
    /// </summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [SwaggerRequestExample(typeof(RefreshRequest), typeof(RefreshRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(AuthenticationResultExample))]
    public async Task<ActionResult<AuthenticationResult>> Refresh(
        RefreshRequest request,
        CancellationToken stoppingToken
    )
    {
        bool fromCookie = string.IsNullOrEmpty(request?.RefreshToken);
        string rawRefreshToken = fromCookie
            ? RefreshTokenCookie.Read(HttpContext)
            : request.RefreshToken;

        SessionEntity session = await jwtTokenService.ValidateRefreshTokenAsync(
            rawRefreshToken,
            stoppingToken
        );
        UserEntity user = session is null
            ? null
            : await userManager.FindByIdAsync(session.UserId.ToString());

        if (user is null || user.IsDisabled)
            return Unauthorized();

        await jwtTokenService.RevokeRefreshTokenAsync(session, stoppingToken);

        LoginResponse response = await IssueTokensAsync(
            user,
            fromCookie ? RefreshTokenDeliveryEnum.Cookie : RefreshTokenDeliveryEnum.Body,
            session.IsPersistent,
            stoppingToken
        );

        return Ok(
            new AuthenticationResult(
                response.AccessToken,
                response.ExpiresAtUtc!.Value,
                response.RefreshToken
            )
        );
    }

    /// <summary>
    ///     This action revokes a refresh token, the one named in the body or otherwise the
    ///     browser's refresh cookie, which is then cleared. Holding the raw refresh token is enough
    ///     to revoke it, so no access token is needed. Always returns 204, even for an unknown
    ///     token. Allows anonymous callers.
    /// </summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [SwaggerRequestExample(typeof(RefreshRequest), typeof(RefreshRequestExample))]
    public async Task<IActionResult> Logout(RefreshRequest request, CancellationToken stoppingToken)
    {
        bool fromCookie = string.IsNullOrEmpty(request?.RefreshToken);
        string rawRefreshToken = fromCookie
            ? RefreshTokenCookie.Read(HttpContext)
            : request.RefreshToken;

        SessionEntity session = await jwtTokenService.ValidateRefreshTokenAsync(
            rawRefreshToken,
            stoppingToken
        );

        if (session is not null)
            await jwtTokenService.RevokeRefreshTokenAsync(session, stoppingToken);

        if (fromCookie)
            RefreshTokenCookie.Clear(HttpContext);

        return NoContent();
    }

    /// <summary>
    ///     This action sets a new password from a password-reset token. It is the second step of
    ///     both <see cref="ForgotPassword" /> and the <c>EmailLink</c> mode of
    ///     <c>POST /api/users/{id}/reset-password</c>, called from the admin console's "set new
    ///     password" page. The caller is not signed in, so it allows anonymous callers;
    ///     <c>ConfirmPasswordResetRequest.token</c> is the only proof of authorization, and
    ///     ASP.NET Core Identity rejects a wrong, expired or used token. An unknown account and an
    ///     undecodable token return the same 400 message, so the response does not reveal whether
    ///     an account exists. A successful reset replaces the account's security stamp and revokes
    ///     every refresh token of the account, so every access token issued before it answers 401
    ///     on its next request.
    /// </summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting(
        ServiceCollectionAdminLoginRateLimitingExtension.PasswordResetEndpointPolicyName
    )]
    [SwaggerRequestExample(
        typeof(ConfirmPasswordResetRequest),
        typeof(ConfirmPasswordResetRequestExample)
    )]
    public async Task<IActionResult> ResetPassword(
        ConfirmPasswordResetRequest request,
        CancellationToken stoppingToken
    )
    {
        UserEntity user = await userManager.FindByIdAsync(request.UserId.ToString());

        string rawToken;
        try
        {
            rawToken = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(request.Token));
        }
        catch (FormatException)
        {
            throw new ValidationException("This password reset link is no longer valid.");
        }

        if (user is null || user.ExternalIdentityProvider == LdapSignInService.ProviderName)
            throw new ValidationException("This password reset link is no longer valid.");

        IdentityResult result = await userManager.ResetPasswordAsync(
            user,
            rawToken,
            request.NewPassword
        );
        result.ThrowIfFailed();

        // Whoever held a session before the reset (possibly the person the reset locks out) must
        // sign in again with the new password.
        await jwtTokenService.RevokeAllRefreshTokensAsync(user.Id, stoppingToken);

        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
        await userManager.UpdateAsync(user);

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        return NoContent();
    }

    /// <summary>
    ///     This action applies a self-service e-mail change from the link
    ///     <see cref="UsersController.ChangeMyEmail" /> e-mailed to the new address, called from the
    ///     admin console's "confirm e-mail change" page. The link may be opened in a browser that
    ///     is not signed in, so it allows anonymous callers; <c>ConfirmEmailChangeRequest.token</c>
    ///     is the only proof, and ASP.NET Core Identity rejects a wrong, expired, reused or
    ///     tampered token, and one issued for another address. An unknown, disabled or mismatched
    ///     account and a bad token return the same 400 message, so the response does not reveal
    ///     whether an account exists. A successful change sets the address, marks it confirmed,
    ///     replaces the account's security stamp and revokes every refresh token, so every session
    ///     of the account must sign in again. A notice goes to the old address when SMTP is
    ///     configured; a failed send is logged and does not undo the change.
    /// </summary>
    [HttpPost("confirm-email-change")]
    [AllowAnonymous]
    [EnableRateLimiting(
        ServiceCollectionAdminLoginRateLimitingExtension.PasswordResetEndpointPolicyName
    )]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [SwaggerRequestExample(
        typeof(ConfirmEmailChangeRequest),
        typeof(ConfirmEmailChangeRequestExample)
    )]
    public async Task<IActionResult> ConfirmEmailChange(
        ConfirmEmailChangeRequest request,
        CancellationToken stoppingToken
    )
    {
        const string invalidLinkMessage = "This e-mail change link is no longer valid.";

        UserEntity user = await userManager.FindByIdAsync(request.UserId.ToString());

        string rawToken;
        try
        {
            rawToken = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(request.Token));
        }
        catch (FormatException)
        {
            throw new ValidationException(invalidLinkMessage);
        }

        // A disabled account cannot sign in, so it must not be able to move its address either.
        if (user is null || user.IsDisabled || string.IsNullOrWhiteSpace(request.Email))
            throw new ValidationException(invalidLinkMessage);

        string oldEmail = user.Email;

        IdentityResult result = await userManager.ChangeEmailAsync(user, request.Email, rawToken);

        // Only a valid token gets past InvalidToken, so a different error (the address was taken
        // in the meantime) is safe to show to the holder of that token.
        if (
            result.Errors.Any(error => error.Code == userManager.ErrorDescriber.InvalidToken().Code)
        )
            throw new ValidationException(invalidLinkMessage);
        result.ThrowIfFailed();

        // ChangeEmailAsync has replaced the security stamp; the refresh tokens go too.
        await jwtTokenService.RevokeAllRefreshTokensAsync(user.Id, stoppingToken);

        user.OriginatingNodeId = clusterOptions.CurrentValue.NodeId;
        await userManager.UpdateAsync(user);

        eventPublisher.Publish(new UserAccountChangedEvent(DateTimeOffset.UtcNow, user.Id));

        // The change has happened and cannot be undone by a failing mail server, so a failed
        // notice is logged and not returned.
        if (
            !string.IsNullOrWhiteSpace(oldEmail)
            && !string.IsNullOrWhiteSpace(emailOptions.CurrentValue.SmtpHost)
        )
        {
            try
            {
                await emailChangeLinkSender.SendChangedNoticeAsync(
                    oldEmail,
                    user.Email,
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

        return NoContent();
    }

    /// <summary>
    ///     This method issues tokens for a newly signed-in account (<see cref="Login" /> or
    ///     <see cref="TwoFactorLogin" />). With cookie delivery the session is persistent only when
    ///     "Remember me" was checked; with body delivery it is always persistent.
    /// </summary>
    private Task<LoginResponse> IssueLoginResponseAsync(
        UserEntity user,
        RefreshTokenDeliveryEnum delivery,
        bool rememberMe,
        CancellationToken stoppingToken
    ) =>
        IssueTokensAsync(
            user,
            delivery,
            delivery == RefreshTokenDeliveryEnum.Body || rememberMe,
            stoppingToken
        );

    /// <summary>
    ///     This method issues an access and refresh token pair and builds the response every
    ///     completed sign-in returns. With cookie delivery the refresh token is written only to the
    ///     <see cref="RefreshTokenCookie" /> cookie and the body's refresh-token field is
    ///     <see langword="null" />.
    /// </summary>
    private async Task<LoginResponse> IssueTokensAsync(
        UserEntity user,
        RefreshTokenDeliveryEnum delivery,
        bool isPersistent,
        CancellationToken stoppingToken
    )
    {
        AccessTokenResult accessToken = await jwtTokenService.CreateAccessTokenAsync(
            user,
            stoppingToken
        );
        RefreshTokenResult refreshToken = await jwtTokenService.CreateRefreshTokenAsync(
            user.Id,
            ClientAddress.Normalize(HttpContext.Connection.RemoteIpAddress)?.ToString()
                ?? "unknown",
            Request.Headers.UserAgent.ToString(),
            isPersistent,
            stoppingToken
        );

        bool asCookie = delivery == RefreshTokenDeliveryEnum.Cookie;
        if (asCookie)
            RefreshTokenCookie.Write(HttpContext, refreshToken.RefreshToken, refreshToken.Session);

        return new LoginResponse(
            false,
            null,
            accessToken.AccessToken,
            accessToken.ExpiresAtUtc,
            asCookie ? null : refreshToken.RefreshToken
        );
    }
}
