using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Entity;

/// <summary>
///     This class stores the principal that claims a DNS owner name in one zone for secure
///     dynamic updates. The claim covers every record set at that name.
/// </summary>
public class DnsNameOwnerEntity : EntityBase
{
    private string name;

    /// <summary>
    ///     This property contains the identifier of the zone that contains the name.
    /// </summary>
    public Guid ZoneId { get; set; }

    /// <summary>
    ///     This property contains the fully qualified owner name, lowercase without a trailing dot.
    /// </summary>
    public string Name
    {
        get => name;
        set => name = value is null ? null : NormalizeName(value);
    }

    /// <summary>
    ///     This property contains the authenticated principal that claims the name.
    /// </summary>
    public string Principal { get; set; }

    /// <summary>
    ///     Canonicalizes DNS owner names for storage and lookup, using the record name convention.
    /// </summary>
    public static string NormalizeName(string name)
    {
        // Rebuild the presentation so decimal escapes identify the same owner as their
        // literal octets. Only the last dot marks the root. A preceding dot can be label data.
        return DnsName.Parse(name).ToString()[..^1].ToLowerInvariant();
    }
}
