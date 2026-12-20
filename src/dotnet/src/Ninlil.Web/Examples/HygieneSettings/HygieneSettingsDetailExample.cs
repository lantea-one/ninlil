using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.HygieneSettings;

/// <summary>Supplies the Swagger example for the current DNS hygiene settings.</summary>
public class HygieneSettingsDetailExample : IExamplesProvider<HygieneSettingsDetail>
{
    /// <summary>Shows a hosted local domain and an exemption for a trusted upstream name.</summary>
    public HygieneSettingsDetail GetExamples() =>
        new(
            AnswerPrivateReverseLocally: true,
            KeepSingleLabelNamesLocal: true,
            LocalDomain: "home.arpa",
            LocalDomainZoneFound: true,
            RebindProtection: true,
            RebindProtectionExemptDomains: ["trusted.example"]
        );
}
