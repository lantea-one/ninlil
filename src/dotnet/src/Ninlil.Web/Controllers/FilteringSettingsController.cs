using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Ninlil.Common.Configuration;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Filtering;
using Ninlil.Dns.Server.Presets;
using Ninlil.Web.Examples.FilteringSettings;
using Ninlil.Web.Examples.Settings;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Options;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     This controller reads and writes <see cref="DnsFilterOptions" />, including the query
///     types to block, list precedence, blocked response settings and CNAME-cloaking checks.
///     <c>FilterListsController</c> and <c>FilterListEntriesController</c> manage the lists
///     and entries. Reading needs
///     <c>filteringsettings:read</c> and writing needs <c>filteringsettings:write</c>.
///     <para>
///         <b>Every field takes effect at once, with no restart.</b> <c>DnsFilterEngine</c> and
///         <c>DnsFilterListExternalRefreshService</c> read <see cref="DnsFilterOptions" /> through
///         <see cref="IOptionsMonitor{TOptions}" />, and <c>DnsFilterEngine</c> is registered
///         whether or not filtering was on at startup, so a fresh install (filtering off by
///         default) can turn it on live. See <c>ServiceCollectionFilteringExtension</c>.
///     </para>
/// </summary>
/// <param name="filterOptions">The current filtering settings.</param>
/// <param name="runtimeConfigurationOptions">Names the JSON configuration file a write is merged into.</param>
/// <param name="configuration">Identifies settings controlled by the environment.</param>
[ApiController]
[Route("api/filtering-settings")]
public class FilteringSettingsController(
    IOptionsMonitor<DnsFilterOptions> filterOptions,
    RuntimeConfigurationOptions runtimeConfigurationOptions,
    IConfiguration configuration
) : ControllerBase
{
    /// <summary>
    ///     This action returns the current filtering settings. Requires
    ///     <c>filteringsettings:read</c>.
    /// </summary>
    [HttpGet]
    [RequirePermission("filteringsettings:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(FilteringSettingsDetailExample))]
    public ActionResult<FilteringSettingsDetail> Get() => Ok(ToDetail(filterOptions.CurrentValue));

    /// <summary>
    ///     Pauses query type, domain and response checks on this server for 1 to 1440 minutes,
    ///     replacing any existing deadline. Client-source rules and parental schedules still
    ///     apply. Requires <c>filteringsettings:write</c>.
    ///     Returns 409 if the environment controls the pause deadline.
    /// </summary>
    [HttpPost("pause")]
    [RequirePermission("filteringsettings:write")]
    [SwaggerRequestExample(typeof(FilteringPauseRequest), typeof(FilteringPauseRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(FilteringPauseStatusExample))]
    public Task<ActionResult<FilteringPauseStatus>> Pause([FromBody] FilteringPauseRequest request)
    {
        if (request is null || request.DurationMinutes is < 1 or > 1440)
            throw new ValidationException("'durationMinutes' must be between 1 and 1440.");

        return SavePauseAsync(DateTimeOffset.UtcNow.AddMinutes(request.DurationMinutes));
    }

    /// <summary>
    ///     Clears the local filtering pause without changing whether filtering is enabled.
    ///     Requires <c>filteringsettings:write</c>.
    ///     Returns 409 if the environment controls the pause deadline.
    /// </summary>
    [HttpPost("resume")]
    [RequirePermission("filteringsettings:write")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(FilteringResumeStatusExample))]
    public Task<ActionResult<FilteringPauseStatus>> Resume() => SavePauseAsync(null);

    private async Task<ActionResult<FilteringPauseStatus>> SavePauseAsync(DateTimeOffset? until)
    {
        // The host loads environment variables above the runtime file. Saving a shadowed
        // deadline would leave the engine and the operator's countdown out of sync.
        const string key =
            DnsFilterOptions.SectionName + ":" + nameof(DnsFilterOptions.PausedUntilUtc);
        if (
            configuration is IConfigurationRoot root
            && root.Providers.OfType<NinlilEnvironmentVariablesConfigurationProvider>()
                .Any(provider => provider.TryGet(key, out _))
        )
            throw new ConflictException(
                "This server controls filter list pauses through NINLIL_DNS_SERVER_FILTERING_PAUSED_UNTIL_UTC."
            );

        await PresetConfigurationFileApplier.ApplyAsync(
            [
                new PresetConfigurationSetting(
                    DnsFilterOptions.SectionName,
                    nameof(DnsFilterOptions.PausedUntilUtc),
                    until
                ),
            ],
            runtimeConfigurationOptions.ConfigurationFilePath
        );

        // The file watcher may still be reloading the options when the caller starts its countdown.
        return Ok(new FilteringPauseStatus(until));
    }

    /// <summary>
    ///     This action merges a partial update into <c>DnsServer:Filtering</c> as an RFC 7396 merge
    ///     patch, written to the configuration file. A field absent from
    ///     <paramref name="patch" /> keeps its value. Send <c>blockedQueryTypes</c> as an array
    ///     of type names, or an empty array to clear it. Every field applies without a restart.
    ///     Returns 400 for invalid query types, an unknown block response mode or precedence,
    ///     or a sinkhole address of the wrong family. Requires <c>filteringsettings:write</c>.
    /// </summary>
    [HttpPatch]
    [RequirePermission("filteringsettings:write")]
    [SwaggerRequestExample(typeof(JsonElement), typeof(FilteringSettingsPatchRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(RuntimeSettingsWriteResultExample))]
    public async Task<ActionResult<RuntimeSettingsWriteResult>> Patch([FromBody] JsonElement patch)
    {
        List<PresetConfigurationSetting> settings = [];

        if (patch.TryGetMergePatchBoolean("enable", out bool enable))
            settings.Add(
                new PresetConfigurationSetting(
                    DnsFilterOptions.SectionName,
                    nameof(DnsFilterOptions.Enable),
                    enable
                )
            );

        if (
            patch.TryGetMergePatchEnum(
                "blockResponseMode",
                out DnsFilterBlockResponseModeEnum blockResponseMode
            )
        )
            settings.Add(
                new PresetConfigurationSetting(
                    DnsFilterOptions.SectionName,
                    nameof(DnsFilterOptions.BlockResponseMode),
                    blockResponseMode.ToString()
                )
            );

        if (
            patch.TryGetMergePatchString(
                "sinkholeAddressV4",
                out string sinkholeAddressV4,
                allowNull: false
            )
        )
        {
            if (
                !IPAddress.TryParse(sinkholeAddressV4, out IPAddress parsedV4)
                || parsedV4.AddressFamily != AddressFamily.InterNetwork
            )
                throw new ValidationException(
                    $"'{sinkholeAddressV4}' is not a valid IPv4 address."
                );

            settings.Add(
                new PresetConfigurationSetting(
                    DnsFilterOptions.SectionName,
                    nameof(DnsFilterOptions.SinkholeAddressV4),
                    sinkholeAddressV4
                )
            );
        }

        if (
            patch.TryGetMergePatchString(
                "sinkholeAddressV6",
                out string sinkholeAddressV6,
                allowNull: false
            )
        )
        {
            if (
                !IPAddress.TryParse(sinkholeAddressV6, out IPAddress parsedV6)
                || parsedV6.AddressFamily != AddressFamily.InterNetworkV6
            )
                throw new ValidationException(
                    $"'{sinkholeAddressV6}' is not a valid IPv6 address."
                );

            settings.Add(
                new PresetConfigurationSetting(
                    DnsFilterOptions.SectionName,
                    nameof(DnsFilterOptions.SinkholeAddressV6),
                    sinkholeAddressV6
                )
            );
        }

        // RFC 2181 §8: a TTL is at most 2^31 - 1.
        if (
            patch.TryGetMergePatchInt32(
                "sinkholeTimeToLiveSeconds",
                out int sinkholeTimeToLiveSeconds,
                0,
                int.MaxValue
            )
        )
            settings.Add(
                new PresetConfigurationSetting(
                    DnsFilterOptions.SectionName,
                    nameof(DnsFilterOptions.SinkholeTimeToLiveSeconds),
                    (uint)sinkholeTimeToLiveSeconds
                )
            );

        if (patch.TryGetMergePatchEnum("precedence", out DnsFilterListPrecedenceEnum precedence))
            settings.Add(
                new PresetConfigurationSetting(
                    DnsFilterOptions.SectionName,
                    nameof(DnsFilterOptions.Precedence),
                    precedence.ToString()
                )
            );

        if (patch.TryGetMergePatchBoolean("blockCnameCloaking", out bool blockCnameCloaking))
            settings.Add(
                new PresetConfigurationSetting(
                    DnsFilterOptions.SectionName,
                    nameof(DnsFilterOptions.BlockCnameCloaking),
                    blockCnameCloaking
                )
            );

        if (patch.TryGetMergePatchField("blockedQueryTypes", out JsonElement blockedQueryTypes))
            settings.Add(
                new PresetConfigurationSetting(
                    DnsFilterOptions.SectionName,
                    nameof(DnsFilterOptions.BlockedQueryTypes),
                    ParseBlockedQueryTypes(blockedQueryTypes)
                )
            );

        if (settings.Count == 0)
            return Ok(new RuntimeSettingsWriteResult("Nothing to change -- the patch was empty."));

        await PresetConfigurationFileApplier.ApplyAsync(
            settings,
            runtimeConfigurationOptions.ConfigurationFilePath
        );

        return Ok(new RuntimeSettingsWriteResult(RuntimeSettingsWriteResult.HotReloadedNote));
    }

    /// <summary>
    ///     Accept DNS type names on the wire and save the enum member names that the options
    ///     binder reads. Keep the first occurrence of each type in the operator's order.
    /// </summary>
    private static string[] ParseBlockedQueryTypes(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
            throw new ValidationException(
                "'blockedQueryTypes' must be an array of DNS type names."
            );

        List<string> names = [];
        HashSet<DnsResourceRecordTypeEnum> seen = [];
        int index = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            string field = $"blockedQueryTypes[{index++}]";
            DnsResourceRecordTypeEnum type;
            try
            {
                type = item.GetEnumName<DnsResourceRecordTypeEnum>(field);
            }
            catch (ValidationException)
            {
                // The generic enum error lists protocol-only types as valid names.
                throw new ValidationException($"'{field}' must be a single DNS query type name.");
            }

            if (!DnsFilterOptions.IsBlockableQueryType(type))
                throw new ValidationException(
                    $"'{field}' cannot block the protocol type '{type}'."
                );

            if (seen.Add(type))
                names.Add(type.ToString());
        }

        return names.ToArray();
    }

    /// <summary>
    ///     This method builds <see cref="FilteringSettingsDetail" /> from the current
    ///     <see cref="DnsFilterOptions" />.
    /// </summary>
    private static FilteringSettingsDetail ToDetail(DnsFilterOptions options) =>
        new(
            options.Enable,
            options.BlockResponseMode,
            options.SinkholeAddressV4,
            options.SinkholeAddressV6,
            options.SinkholeTimeToLiveSeconds,
            options.Precedence,
            options.BlockCnameCloaking,
            [
                .. (options.BlockedQueryTypes ?? [])
                    .Where(DnsFilterOptions.IsBlockableQueryType)
                    .Distinct(),
            ],
            options.PausedUntilUtc > DateTimeOffset.UtcNow
                ? options.PausedUntilUtc?.ToUniversalTime()
                : null
        );
}
