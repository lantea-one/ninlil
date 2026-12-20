// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>Reports the DNS hygiene settings and the status of the local domain.</summary>
/// <param name="AnswerPrivateReverseLocally">Whether to answer locally scoped reverse zones locally before global forwarding or recursion.</param>
/// <param name="KeepSingleLabelNamesLocal">Whether an unknown single-label name returns NXDOMAIN without using an upstream.</param>
/// <param name="LocalDomain">The domain appended to bare names for lookup in hosted zones, or empty when disabled.</param>
/// <param name="LocalDomainZoneFound">Whether an active authoritative zone serves the configured local domain.</param>
/// <param name="RebindProtection">Whether to remove private addresses from upstream answers.</param>
/// <param name="RebindProtectionExemptDomains">Domains allowed to resolve to private addresses, including their descendants.</param>
public record HygieneSettingsDetail(
    bool AnswerPrivateReverseLocally,
    bool KeepSingleLabelNamesLocal,
    string LocalDomain,
    bool LocalDomainZoneFound,
    bool RebindProtection,
    IReadOnlyList<string> RebindProtectionExemptDomains
);
