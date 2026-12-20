using System.Globalization;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Validates a single DNS name for a filter check or a custom domain entry.
///     Both operations use the ASCII form seen by the live DNS matcher.
/// </summary>
internal static class FilterDomainInput
{
    /// <summary>Parses a non-root name within the filter preview's domain length limit.</summary>
    public static DnsName Parse(string domain)
    {
        const int limit = FilterPatternPreviewController.MaxSampleDomainLength;
        if (string.IsNullOrWhiteSpace(domain) || domain.Length > limit)
            throw new ValidationException($"Provide a domain of at most {limit} characters.");

        string value = domain.Trim();
        if (
            value.Any(c =>
                char.IsWhiteSpace(c) || char.IsControl(c) || c is '*' or '\\' or '/' or ':'
            )
        )
            throw new ValidationException("Provide a DNS name without patterns, escapes or a URL.");

        try
        {
            value = new IdnMapping().GetAscii(value);
        }
        catch (ArgumentException)
        {
            throw new ValidationException("The domain is not a valid DNS name.");
        }

        if (!DnsName.TryParse(value, out DnsName name) || name.IsRoot)
            throw new ValidationException("Provide a DNS name other than the root.");

        return name;
    }
}
