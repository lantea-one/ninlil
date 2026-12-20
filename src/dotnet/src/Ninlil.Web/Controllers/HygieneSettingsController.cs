using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Authoritative.Hygiene;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Presets;
using Ninlil.Web.Examples.HygieneSettings;
using Ninlil.Web.Examples.Settings;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Options;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Reads and updates live DNS hygiene settings for local name resolution and upstream
///     reply filtering. Read and write permissions are independent.
/// </summary>
/// <param name="hygieneOptions">The settings in effect on this server.</param>
/// <param name="runtimeConfigurationOptions">Names the runtime JSON file used for writes.</param>
/// <param name="localDomain">Checks the configured domain against the authoritative zone cache.</param>
[ApiController]
[Route("api/hygiene-settings")]
public class HygieneSettingsController(
    IOptionsMonitor<DnsHygieneOptions> hygieneOptions,
    RuntimeConfigurationOptions runtimeConfigurationOptions,
    LocalDomainHostNameSource localDomain
) : ControllerBase
{
    /// <summary>
    ///     Returns the effective DNS hygiene settings and whether this server hosts the configured
    ///     local domain. Requires <c>hygienesettings:read</c>.
    /// </summary>
    [HttpGet]
    [RequirePermission("hygienesettings:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(HygieneSettingsDetailExample))]
    public ActionResult<HygieneSettingsDetail> Get()
    {
        DnsHygieneOptions current = hygieneOptions.CurrentValue;
        return Ok(
            new HygieneSettingsDetail(
                current.AnswerPrivateReverseLocally,
                current.KeepSingleLabelNamesLocal,
                current.LocalDomain,
                localDomain.HasHostedZone(current.LocalDomain),
                current.RebindProtection,
                current.RebindProtectionExemptDomains
            )
        );
    }

    /// <summary>
    ///     Applies an RFC 7396 merge patch to the hygiene settings without a restart. Omitted
    ///     fields keep their values. Supply an empty string to disable the local domain or an
    ///     empty array to clear exempt domains. Returns 400 for invalid fields. Requires
    ///     <c>hygienesettings:write</c>.
    /// </summary>
    [HttpPatch]
    [RequirePermission("hygienesettings:write")]
    [SwaggerRequestExample(typeof(JsonElement), typeof(HygieneSettingsPatchRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(RuntimeSettingsWriteResultExample))]
    public async Task<ActionResult<RuntimeSettingsWriteResult>> Patch([FromBody] JsonElement patch)
    {
        List<PresetConfigurationSetting> settings = [];

        if (
            patch.TryGetMergePatchBoolean(
                "answerPrivateReverseLocally",
                out bool answerPrivateReverseLocally
            )
        )
            settings.Add(
                new(
                    DnsHygieneOptions.SectionName,
                    nameof(DnsHygieneOptions.AnswerPrivateReverseLocally),
                    answerPrivateReverseLocally
                )
            );

        if (
            patch.TryGetMergePatchBoolean(
                "keepSingleLabelNamesLocal",
                out bool keepSingleLabelNamesLocal
            )
        )
            settings.Add(
                new(
                    DnsHygieneOptions.SectionName,
                    nameof(DnsHygieneOptions.KeepSingleLabelNamesLocal),
                    keepSingleLabelNamesLocal
                )
            );

        if (patch.TryGetMergePatchString("localDomain", out string domain, allowNull: false))
            settings.Add(
                new(
                    DnsHygieneOptions.SectionName,
                    nameof(DnsHygieneOptions.LocalDomain),
                    domain.Length == 0 ? "" : ParseDomain(domain, "localDomain")
                )
            );

        if (patch.TryGetMergePatchBoolean("rebindProtection", out bool rebindProtection))
            settings.Add(
                new(
                    DnsHygieneOptions.SectionName,
                    nameof(DnsHygieneOptions.RebindProtection),
                    rebindProtection
                )
            );

        if (
            patch.TryGetMergePatchStringList(
                "rebindProtectionExemptDomains",
                out List<string> exemptions,
                allowNull: false
            )
        )
        {
            string[] domains =
            [
                .. exemptions
                    .Select(text => ParseDomain(text, "rebindProtectionExemptDomains"))
                    .Distinct(StringComparer.Ordinal),
            ];
            settings.Add(
                new(
                    DnsHygieneOptions.SectionName,
                    nameof(DnsHygieneOptions.RebindProtectionExemptDomains),
                    domains
                )
            );
        }

        if (settings.Count == 0)
            return Ok(new RuntimeSettingsWriteResult("Nothing to change -- the patch was empty."));

        await PresetConfigurationFileApplier.ApplyAsync(
            settings,
            runtimeConfigurationOptions.ConfigurationFilePath
        );

        return Ok(new RuntimeSettingsWriteResult(RuntimeSettingsWriteResult.HotReloadedNote));
    }

    private static string ParseDomain(string text, string field)
    {
        // These names identify a zone or its descendants. Restrict input to ordinary labels
        // so whitespace, escapes and wildcard notation cannot become unintended literal names.
        if (
            !text.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'
            )
            || !DnsName.TryParse(text, out DnsName name)
            || name.IsRoot
        )
            throw new ValidationException(
                $"'{text}' is not a valid domain name for '{field}'. Use letters, digits, hyphens and underscores separated by dots."
            );

        return name.ToCanonicalLower().ToString().TrimEnd('.');
    }
}
