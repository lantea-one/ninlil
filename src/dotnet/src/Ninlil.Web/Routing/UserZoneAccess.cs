// Define our namespace.
namespace Ninlil.Web.Routing;

/// <summary>
///     The authenticated account's current zone restriction, read from the primary before the
///     request selects a data replica. A null list means unrestricted and an empty list grants none.
/// </summary>
public sealed record UserZoneAccess(Guid[] AllowedZoneIds)
{
    /// <summary>Checks a zone reference without granting an operation the caller lacks.</summary>
    public bool Allows(Guid zoneId) => AllowedZoneIds is null || AllowedZoneIds.Contains(zoneId);

    /// <summary>Hides links to zones outside the reader's view.</summary>
    public Guid? VisibleReference(Guid? id) => id.HasValue && Allows(id.Value) ? id : null;
}
