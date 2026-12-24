using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Identity.Authorization;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Server.Presets;
using Ninlil.Web.Examples.Settings;
using Ninlil.Web.Examples.Sso;
using Ninlil.Web.Extension;
using Ninlil.Web.Models;
using Ninlil.Web.Options;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Controllers;

/// <summary>
///     Configures explicit directory sign-in. Only unrestricted administrators may select
///     the server that receives directory passwords and the roles its groups confer.
/// </summary>
[ApiController]
[Route("api/ldap-settings")]
public sealed class LdapSettingsController(
    IOptionsMonitor<LdapOptions> options,
    RuntimeConfigurationOptions runtime,
    IUserRepository users,
    IRoleRepository roles
) : ControllerBase
{
    /// <summary>Returns the effective LDAP configuration. Requires <c>ssosettings:read</c>.</summary>
    [HttpGet]
    [RequirePermission("ssosettings:read")]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(LdapSettingsDetailExample))]
    public ActionResult<LdapSettingsDetail> Get()
    {
        LdapOptions value = options.CurrentValue;
        return Ok(
            new LdapSettingsDetail(
                value.Enable,
                value.Host,
                value.Port,
                value.UserDnTemplate,
                value.GroupMappings
            )
        );
    }

    /// <summary>
    ///     Applies a partial update to Identity:Ldap. Supply an array to replace all group mappings.
    ///     Each mapping is a role UUID followed by a vertical bar and a direct group DN.
    ///     Requires ssosettings:write and an unrestricted account with the wildcard permission.
    /// </summary>
    [HttpPatch]
    [RequirePermission("ssosettings:write")]
    [SwaggerRequestExample(typeof(JsonElement), typeof(LdapSettingsPatchRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(RuntimeSettingsWriteResultExample))]
    public async Task<ActionResult<RuntimeSettingsWriteResult>> Patch(
        [FromBody] JsonElement patch,
        CancellationToken stoppingToken
    )
    {
        if (
            User.GetUserId() is not Guid id
            || User.GetUnheldPermissions([PermissionAuthorizationHandler.WildcardPermission]).Count
                != 0
        )
            return Forbid();
        UserEntity caller = await users.GetByIdAsync(id, stoppingToken);
        if (caller is not { IsDisabled: false, AllowedZoneIds: null })
            return Forbid();

        LdapOptions current = options.CurrentValue;
        LdapOptions proposed = new()
        {
            Enable = current.Enable,
            Host = current.Host,
            Port = current.Port,
            UserDnTemplate = current.UserDnTemplate,
            GroupMappings = current.GroupMappings,
        };
        List<PresetConfigurationSetting> settings = [];
        void Set(string key, object value) =>
            settings.Add(new(LdapOptions.SectionName, key, value));
        if (patch.TryGetMergePatchBoolean("enable", out bool enable))
            Set(nameof(LdapOptions.Enable), proposed.Enable = enable);
        if (patch.TryGetMergePatchString("host", out string host, allowNull: false))
            Set(nameof(LdapOptions.Host), proposed.Host = host);
        if (patch.TryGetMergePatchInt32("port", out int port, 1, 65535))
            Set(nameof(LdapOptions.Port), proposed.Port = port);
        if (patch.TryGetMergePatchString("userDnTemplate", out string template, allowNull: false))
            Set(nameof(LdapOptions.UserDnTemplate), proposed.UserDnTemplate = template);
        if (
            patch.TryGetMergePatchStringList(
                "groupMappings",
                out List<string> mappings,
                allowNull: false
            )
        )
            Set(nameof(LdapOptions.GroupMappings), proposed.GroupMappings = [.. mappings]);

        if (settings.Count == 0)
            return Ok(new RuntimeSettingsWriteResult("Nothing to change."));
        // An administrator must be able to turn sign-in off even after a role was deleted.
        if (
            !(
                settings.Count == 1
                && settings[0].Key == nameof(LdapOptions.Enable)
                && !proposed.Enable
            )
        )
        {
            if (proposed.ValidationError() is string error)
                throw new ValidationException(error);
            if (proposed.Enable || mappings is not null)
            {
                Guid[] ids = proposed
                    .GroupMappings.Select(m => Guid.Parse(m[..36]))
                    .Distinct()
                    .ToArray();
                if (
                    ids.Length > 0
                    && (
                        await roles.ListIdsAsync(role => ids.Contains(role.Id), stoppingToken)
                    ).Count != ids.Length
                )
                    throw new ValidationException(
                        "Every LDAP group mapping must reference an existing role."
                    );
            }
        }

        await PresetConfigurationFileApplier.ApplyAsync(settings, runtime.ConfigurationFilePath);
        return Ok(new RuntimeSettingsWriteResult(RuntimeSettingsWriteResult.HotReloadedNote));
    }
}
