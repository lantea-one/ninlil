// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     This record contains the password rules and e-mail change confirmation policy returned
///     by <c>GET /api/identity-settings</c>. A <c>PATCH</c> accepts any subset of these fields.
/// </summary>
/// <param name="RequiredLength">The fewest characters a new password may contain.</param>
/// <param name="RequiredUniqueChars">The fewest distinct characters a new password must contain.</param>
/// <param name="RequireDigit">Whether a new password must contain at least one digit.</param>
/// <param name="RequireLowercase">Whether a new password must contain at least one lowercase letter.</param>
/// <param name="RequireUppercase">Whether a new password must contain at least one uppercase letter.</param>
/// <param name="RequireNonAlphanumeric">Whether a new password must contain at least one non-alphanumeric character.</param>
/// <param name="RequireEmailChangeConfirmation">
///     Whether a user who changes their own e-mail address must first confirm the new one through
///     an e-mailed link (<c>Identity:EmailChange:RequireConfirmation</c>).
/// </param>
public record IdentitySettingsDetail(
    int RequiredLength,
    int RequiredUniqueChars,
    bool RequireDigit,
    bool RequireLowercase,
    bool RequireUppercase,
    bool RequireNonAlphanumeric,
    bool RequireEmailChangeConfirmation
);
