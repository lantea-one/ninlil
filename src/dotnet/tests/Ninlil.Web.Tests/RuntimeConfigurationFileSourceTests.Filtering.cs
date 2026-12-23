using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Server.Filtering;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises query type filtering through a separate host watching its own settings file.
/// </summary>
public partial class RuntimeConfigurationFileSourceTests
{
    /// <summary>
    ///     A PATCH stores unique binder names, GET returns the DNS names, and an empty array
    ///     clears all types without restarting the host.
    /// </summary>
    [Fact]
    public async Task FilteringSettings_BlockedQueryTypes_ReloadAndClearWithoutRestart()
    {
        const string url = "/api/filtering-settings";
        using TempSettingsFile file = new();
        using EnvironmentScope scope = new((FilePathVariable, file.Path));
        using WebApplicationFactory<Program> host = factory.CreateSecondHost(_ => { });
        using HttpClient client = await SignInAsAdminAsync(host);
        IOptionsMonitor<DnsFilterOptions> monitor = host.Services.GetRequiredService<
            IOptionsMonitor<DnsFilterOptions>
        >();

        using HttpResponseMessage write = await client.PatchAsJsonAsync(
            url,
            new { blockedQueryTypes = new[] { "aaaa", "HTTPS", "AAAA", "Any" } }
        );
        write.EnsureSuccessStatusCode();
        RuntimeSettingsWriteResult result =
            await write.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
        Assert.Equal(RuntimeSettingsWriteResult.HotReloadedNote, result.Note);
        await WaitForAsync(() => monitor.CurrentValue.BlockedQueryTypes.Length == 3);
        JsonElement settings = await client.GetFromJsonAsync<JsonElement>(url);
        Assert.Equal(
            ["AAAA", "HTTPS", "ANY"],
            settings
                .GetProperty("blockedQueryTypes")
                .EnumerateArray()
                .Select(type => type.GetString())
        );

        using HttpResponseMessage unrelated = await client.PatchAsJsonAsync(
            url,
            new { sinkholeTimeToLiveSeconds = 120 }
        );
        unrelated.EnsureSuccessStatusCode();
        JsonNode saved = JsonNode.Parse(await File.ReadAllTextAsync(file.Path));
        Assert.Equal(
            ["Aaaa", "Https", "Any"],
            saved["DnsServer"]
                ["Filtering"]["BlockedQueryTypes"]
                .AsArray()
                .Select(type => type.GetValue<string>())
        );

        using HttpResponseMessage clear = await client.PatchAsJsonAsync(
            url,
            new { blockedQueryTypes = Array.Empty<string>() }
        );
        clear.EnsureSuccessStatusCode();
        await WaitForAsync(() => monitor.CurrentValue.BlockedQueryTypes.Length == 0);
        FilteringSettingsDetail detail = await client.GetFromJsonAsync<FilteringSettingsDetail>(
            url
        );
        Assert.Empty(detail.BlockedQueryTypes);
        Assert.Equal(120u, detail.SinkholeTimeToLiveSeconds);
    }
}
