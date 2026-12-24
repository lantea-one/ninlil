using System.Security.Authentication;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Ninlil.Common.Extension.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Server.Core.Certificates;
using Ninlil.Dns.Server.Core.Transport;
using Ninlil.Dns.Server.Presets;
using Ninlil.Web.Examples.Settings;
using Ninlil.Web.Examples.WebListenSettings;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Options;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     This controller reads and writes <see cref="WebListenOptions" />: the ports, listen
///     addresses, HTTP/3 setting and certificate of the web listener that serves the REST API, the admin
///     console, the SignalR hub and DNS-over-HTTPS. Reading needs
///     <c>weblistensettings:read</c> and writing needs <c>weblistensettings:write</c>.
///     <para>
///         <b>A write is saved now and applied at the next restart, never live.</b>
///         <c>Program.cs</c> reads <see cref="WebListenOptions" /> once, before <c>Build()</c>, to
///         bind Kestrel's HTTP and HTTPS sockets, including the one serving this request. Unlike
///         the DNS-over-TLS, DNS-over-QUIC and DNSCrypt listeners, it has no
///         <see cref="Web.Services.IManagedServiceRegistry" /> entry that could restart just this
///         listener, so <see cref="RuntimeSettingsWriteResult.WebListenRestartRequiredNote" />
///         always asks for a full process restart. Rebinding Kestrel in-process is not attempted,
///         because a bad port or certificate could cut off the session making the change with no
///         way back. The admin console therefore shows a confirmation dialog before a write,
///         warning that the operator must reconnect at the new address after restarting.
///     </para>
/// </summary>
/// <param name="webListenOptions">
///     The <see cref="WebListenOptions" /> instance <c>Program.cs</c> built at startup and
///     registered as a singleton, which also configured Kestrel. It is never rebuilt from the
///     file, since these settings are never live.
/// </param>
/// <param name="runtimeConfigurationOptions">Names the JSON configuration file a write is merged into.</param>
[ApiController]
[Route("api/web-listen-settings")]
public class WebListenSettingsController(
    WebListenOptions webListenOptions,
    RuntimeConfigurationOptions runtimeConfigurationOptions
) : ControllerBase
{
    /// <summary>
    ///     This action returns the web listener settings as they were at startup; a saved change
    ///     shows here only after a restart. The certificate password is never returned, only
    ///     whether one is set. Requires <c>weblistensettings:read</c>.
    /// </summary>
    [HttpGet]
    [RequirePermission("weblistensettings:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(WebListenSettingsDetailExample))]
    public ActionResult<WebListenSettingsDetail> Get() =>
        Ok(
            new WebListenSettingsDetail(
                webListenOptions.HttpPort,
                webListenOptions.HttpsPort,
                [.. ListenAddressList.Split(webListenOptions.ListenAddresses)],
                ToCertificateDetail(webListenOptions.Certificate),
                webListenOptions.EnableHttp3
            )
        );

    /// <summary>
    ///     This action merges a partial update into <c>DnsServer:Web</c> as an RFC 7396 merge
    ///     patch, written to the configuration file. The change is written to
    ///     the file and applied only after a full restart. Returns 400 for a field of the wrong JSON
    ///     type (including a non-boolean <c>enableHttp3</c>), a port outside 1-65535,
    ///     an invalid listen address, a certificate poll interval
    ///     that is not positive or exceeds the timer limit, or an unknown TLS protocol name.
    ///     Requires <c>weblistensettings:write</c>.
    /// </summary>
    [HttpPatch]
    [RequirePermission("weblistensettings:write")]
    [SwaggerRequestExample(typeof(JsonElement), typeof(WebListenSettingsPatchRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(RuntimeSettingsWriteResultExample))]
    public async Task<ActionResult<RuntimeSettingsWriteResult>> Patch([FromBody] JsonElement patch)
    {
        List<PresetConfigurationSetting> settings = [];

        if (patch.TryGetMergePatchInt32("httpPort", out int httpPort, 1, 65535))
            settings.Add(
                new PresetConfigurationSetting(
                    WebListenOptions.SectionName,
                    nameof(WebListenOptions.HttpPort),
                    httpPort
                )
            );

        if (patch.TryGetMergePatchInt32("httpsPort", out int httpsPort, 1, 65535))
            settings.Add(
                new PresetConfigurationSetting(
                    WebListenOptions.SectionName,
                    nameof(WebListenOptions.HttpsPort),
                    httpsPort
                )
            );

        if (patch.TryGetMergePatchBoolean("enableHttp3", out bool enableHttp3))
            settings.Add(
                new PresetConfigurationSetting(
                    WebListenOptions.SectionName,
                    nameof(WebListenOptions.EnableHttp3),
                    enableHttp3
                )
            );

        if (patch.TryGetMergePatchField("listenAddresses", out JsonElement listenAddresses))
            settings.Add(
                new PresetConfigurationSetting(
                    WebListenOptions.SectionName,
                    nameof(WebListenOptions.ListenAddresses),
                    ValidateListenAddresses(listenAddresses)
                )
            );

        if (patch.TryGetMergePatchField("certificate", out JsonElement certificateElement))
            AddCertificateSettings(certificateElement, settings);

        if (settings.Count == 0)
            return Ok(new RuntimeSettingsWriteResult("Nothing to change -- the patch was empty."));

        await PresetConfigurationFileApplier.ApplyAsync(
            settings,
            runtimeConfigurationOptions.ConfigurationFilePath
        );

        return Ok(
            new RuntimeSettingsWriteResult(RuntimeSettingsWriteResult.WebListenRestartRequiredNote)
        );
    }

    /// <summary>
    ///     This method checks a <c>listenAddresses</c> field (a JSON array of IP address literals;
    ///     empty means every address) and returns the comma-separated form the configuration file
    ///     stores, using the same rules as the DNS transports' <c>listenAddresses</c> (see
    ///     <see cref="ListenAddressList" />). A malformed entry returns 400 naming it, rather than
    ///     being saved and skipped by the listener at the next start.
    /// </summary>
    private static string ValidateListenAddresses(JsonElement element)
    {
        if (
            element.ValueKind != JsonValueKind.Array
            || element.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String)
        )
            throw new ValidationException(
                "'listenAddresses' must be a JSON array of IP address strings (for example "
                    + "[\"192.168.1.10\", \"127.0.0.1\"]), or an empty array to listen on every address."
            );

        if (
            !ListenAddressList.TryValidate(
                element.EnumerateArray().Select(item => item.GetString()),
                out List<System.Net.IPAddress> addresses,
                out string error
            )
        )
            throw new ValidationException($"'listenAddresses': {error}");

        return ListenAddressList.Join(addresses);
    }

    /// <summary>
    ///     This method builds <see cref="TlsCertificateSettingsDetail" /> from
    ///     <see cref="TlsCertificateOptions" />. <see cref="TransportSettingsController" /> has its
    ///     own copy for DNS-over-TLS and DNS-over-QUIC; these small helpers are kept per
    ///     controller.
    /// </summary>
    private static TlsCertificateSettingsDetail ToCertificateDetail(
        TlsCertificateOptions options
    ) =>
        new(
            options.PfxPath,
            !string.IsNullOrEmpty(options.PfxPassword),
            [.. options.EffectiveSelfSignedSubjectAlternativeNames],
            options.CertificateReloadPollInterval,
            options.AllowedProtocols == SslProtocols.None
                ? []
                :
                [
                    .. options
                        .AllowedProtocols.ToString()
                        .Split(", ", StringSplitOptions.RemoveEmptyEntries),
                ]
        );

    /// <summary>
    ///     This method adds a setting under <c>DnsServer:Web:Certificate</c> for each field present
    ///     in the <c>certificate</c> sub-object, like the <c>AddCertificateSettings</c> helper in
    ///     <see cref="TransportSettingsController" />. Unlike that version, it does not track which
    ///     fields need a restart: every field here does.
    /// </summary>
    private static void AddCertificateSettings(
        JsonElement certificateElement,
        List<PresetConfigurationSetting> settings
    )
    {
        const string certificateSectionPath = $"{WebListenOptions.SectionName}:Certificate";

        if (certificateElement.ValueKind != JsonValueKind.Object)
            throw new ValidationException("'certificate' must be a JSON object.");

        if (
            certificateElement.TryGetMergePatchString(
                "pfxPath",
                out string pfxPath,
                true,
                "certificate.pfxPath"
            )
        )
            settings.Add(
                new PresetConfigurationSetting(
                    certificateSectionPath,
                    nameof(TlsCertificateOptions.PfxPath),
                    pfxPath ?? string.Empty
                )
            );

        if (
            certificateElement.TryGetMergePatchString(
                "pfxPassword",
                out string pfxPassword,
                true,
                "certificate.pfxPassword"
            )
        )
            settings.Add(
                new PresetConfigurationSetting(
                    certificateSectionPath,
                    nameof(TlsCertificateOptions.PfxPassword),
                    pfxPassword ?? string.Empty
                )
            );

        if (
            certificateElement.TryGetMergePatchStringList(
                "selfSignedSubjectAlternativeNames",
                out List<string> subjectAlternativeNames,
                false,
                "certificate.selfSignedSubjectAlternativeNames"
            )
        )
            settings.Add(
                new PresetConfigurationSetting(
                    certificateSectionPath,
                    nameof(TlsCertificateOptions.SelfSignedSubjectAlternativeNames),
                    subjectAlternativeNames
                )
            );

        // The certificate watcher passes this to Task.Delay (or a timer).
        if (
            certificateElement.TryGetMergePatchDuration(
                "certificateReloadPollInterval",
                out TimeSpan certificateReloadPollInterval,
                TimeSpan.FromTicks(1),
                JsonElementMergePatchExtension.TimerMaximum,
                "certificate.certificateReloadPollInterval"
            )
        )
            settings.Add(
                new PresetConfigurationSetting(
                    certificateSectionPath,
                    nameof(TlsCertificateOptions.CertificateReloadPollInterval),
                    certificateReloadPollInterval.ToString()
                )
            );

        if (
            certificateElement.TryGetMergePatchField(
                "allowedProtocols",
                out JsonElement allowedProtocolsElement
            )
        )
            settings.Add(
                new PresetConfigurationSetting(
                    certificateSectionPath,
                    nameof(TlsCertificateOptions.AllowedProtocols),
                    ParseAllowedProtocols(allowedProtocolsElement)
                )
            );
    }

    /// <summary>
    ///     This method combines an <c>allowedProtocols</c> field (a JSON array of TLS protocol
    ///     names) into the comma-joined flags string
    ///     <see cref="TlsCertificateOptions.AllowedProtocols" /> binds from, as the copy in
    ///     <see cref="TransportSettingsController" /> does. An empty array stores <c>None</c>,
    ///     which lets the runtime choose.
    /// </summary>
    private static string ParseAllowedProtocols(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw new ValidationException(
                "'certificate.allowedProtocols' must be a JSON array of TLS protocol names (for "
                    + "example [\"Tls12\", \"Tls13\"]), or an empty array to let the runtime "
                    + "negotiate its own default."
            );

        SslProtocols combined = SslProtocols.None;

        foreach (JsonElement item in element.EnumerateArray())
        {
            string name = item.ValueKind == JsonValueKind.String ? item.GetString() : null;

            if (
                !EnumNameParser.TryParseName(name, ignoreCase: true, out SslProtocols parsed)
                || parsed == SslProtocols.None
            )
                throw new ValidationException(
                    $"'{name}' is not a valid TLS protocol name. Each entry must be one name, "
                        + $"never a number or a list. Valid values: {EnumNameParser.GetNames<SslProtocols>()}."
                );

            combined |= parsed;
        }

        return combined == SslProtocols.None ? nameof(SslProtocols.None) : combined.ToString();
    }
}
