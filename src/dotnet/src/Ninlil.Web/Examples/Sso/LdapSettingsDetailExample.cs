using System.Text.Json;
using Ninlil.Web.Models;
using Swashbuckle.AspNetCore.Filters;

// Define our namespace.
namespace Ninlil.Web.Examples.Sso;

/// <summary>Shows how the directory settings endpoint maps a group to an existing role ID.</summary>
public sealed class LdapSettingsDetailExample : IExamplesProvider<LdapSettingsDetail>
{
    /// <summary>Returns an LDAPS configuration for a directory under example.test.</summary>
    public LdapSettingsDetail GetExamples() =>
        new(
            true,
            "directory.example.test",
            636,
            "uid={username},ou=people,dc=example,dc=test",
            ["48cb69cc-b7d0-4be0-98fc-639493705d3c|cn=dns-editors,ou=groups,dc=example,dc=test"]
        );
}

/// <summary>Illustrates the JSON merge patch accepted by the LDAP settings endpoint.</summary>
public sealed class LdapSettingsPatchRequestExample : IExamplesProvider<JsonElement>
{
    /// <summary>Includes all settings for initial setup. A later patch can omit unchanged fields.</summary>
    public JsonElement GetExamples() =>
        JsonSerializer.SerializeToElement(
            new LdapSettingsDetailExample().GetExamples(),
            JsonSerializerOptions.Web
        );
}
