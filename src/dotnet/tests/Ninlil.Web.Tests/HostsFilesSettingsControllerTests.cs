using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration.Memory;
using Ninlil.Dns.Server.HostsFiles;
using Ninlil.Web.ClusterSync;
using Ninlil.Web.Models;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>Exercises hosts-file settings over HTTP and observes reloads on an isolated host with a watched runtime file.</summary>
[Collection(WebTestCollection.Name)]
public sealed class HostsFilesSettingsControllerTests(NinlilDnsWebApplicationFactory factory)
{
    private const string Route = "/api/hosts-files-settings";

    /// <summary>Only fully qualified paths are accepted.</summary>
    [Fact]
    public async Task Patch_WithARelativePath_Returns400()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        using HttpResponseMessage response = await client.PatchAsJsonAsync(
            Route,
            new { paths = new[] { "relative/hosts" } }
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Rejects an oversized list before saving changes.</summary>
    [Fact]
    public async Task Patch_WithMoreThan32Paths_Returns400()
    {
        using HttpClient client = await CreateAuthenticatedClientAsync();
        string[] paths = Enumerable
            .Range(0, 33)
            .Select(index => Path.Combine(Path.GetTempPath(), $"hosts-{index}"))
            .ToArray();
        using HttpResponseMessage response = await client.PatchAsJsonAsync(Route, new { paths });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Applies changes to the status in path order and preserves an explicitly empty list.</summary>
    [Fact]
    public async Task Patch_ChangesPaths_StatusReloadsWithoutRestart()
    {
        string dir = Directory.CreateTempSubdirectory("ninlil-hosts-api-").FullName;
        string file = Path.Combine(dir, "hosts");
        string missing = Path.Combine(dir, "missing");
        string lowerPriorityFirst = Path.Combine(dir, "lower-first");
        string lowerPrioritySecond = Path.Combine(dir, "lower-second");
        const string invalidLine = "test-sensitive-invalid-line";

        try
        {
            await File.WriteAllTextAsync(file, $"192.0.2.10 nas.example\n{invalidLine}\n");
            using WebApplicationFactory<Program> host = CreateReloadingHost(
                Path.Combine(dir, "runtime", "settings.json"),
                lowerPriorityFirst,
                lowerPrioritySecond
            );
            using HttpClient client = await CreateAuthenticatedClientAsync(host);
            await WaitForStatusPathsAsync(client, lowerPriorityFirst, lowerPrioritySecond);

            using HttpResponseMessage write = await client.PatchAsJsonAsync(
                Route,
                new { paths = new[] { missing, file }, pollInterval = "00:00:01" }
            );
            write.EnsureSuccessStatusCode();
            RuntimeSettingsWriteResult result =
                await write.Content.ReadFromJsonAsync<RuntimeSettingsWriteResult>();
            Assert.Equal(RuntimeSettingsWriteResult.HotReloadedNote, result.Note);
            HostsFileStatus[] statuses = await WaitForStatusPathsAsync(client, missing, file);
            Assert.Equal("Missing", statuses[0].Kind);
            Assert.NotEmpty(statuses[0].LastError);
            Assert.Equal("File", statuses[1].Kind);
            Assert.Equal(1, statuses[1].EntriesLoaded);
            Assert.Equal(1, statuses[1].InvalidLines);
            Assert.NotNull(statuses[1].LastLoadUtc);
            Assert.DoesNotContain(invalidLine, await client.GetStringAsync(Route + "/status"));

            using HttpResponseMessage reorder = await client.PatchAsJsonAsync(
                Route,
                new { paths = new[] { file, missing } }
            );
            reorder.EnsureSuccessStatusCode();
            HostsFileStatus[] reordered = await client.GetFromJsonAsync<HostsFileStatus[]>(
                Route + "/status"
            );
            Assert.Equal(new[] { file, missing }, reordered.Select(status => status.Path));

            using HttpResponseMessage shorten = await client.PatchAsJsonAsync(
                Route,
                new { paths = new[] { file } }
            );
            shorten.EnsureSuccessStatusCode();
            await WaitForStatusPathsAsync(client, file);
            Assert.Equal(
                new[] { file },
                (await client.GetFromJsonAsync<HostsFilesSettingsDetail>(Route)).Paths
            );

            using HttpResponseMessage clear = await client.PatchAsJsonAsync(
                Route,
                new { paths = Array.Empty<string>() }
            );
            clear.EnsureSuccessStatusCode();
            await WaitForStatusPathsAsync(client);
            Assert.Empty((await client.GetFromJsonAsync<HostsFilesSettingsDetail>(Route)).Paths);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>Read permission allows inspection of status without granting writes.</summary>
    [Fact]
    public async Task Patch_WithOnlyReadPermission_Returns403()
    {
        using HttpClient admin = await CreateAuthenticatedClientAsync();
        string name = $"hosts-reader-{Guid.NewGuid():N}";
        const string password = "Test-Hosts-Reader-2026!";
        using HttpResponseMessage creation = await admin.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(name, password, $"{name}@example.test", "Hosts Reader")
        );
        creation.EnsureSuccessStatusCode();
        UserSummary created = await creation.Content.ReadFromJsonAsync<UserSummary>();

        using HttpResponseMessage grant = await admin.PostAsJsonAsync(
            $"/api/users/{created.Id}/permissions",
            new UserPermissionRequest("hostsfilessettings:read")
        );
        Assert.Equal(HttpStatusCode.NoContent, grant.StatusCode);

        using HttpClient reader = await SignInAsync(name, password);
        using HttpResponseMessage read = await reader.GetAsync(Route);
        using HttpResponseMessage status = await reader.GetAsync(Route + "/status");
        using HttpResponseMessage patch = await reader.PatchAsJsonAsync(Route, new { });
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, patch.StatusCode);
    }

    /// <summary>Configured file paths represent node-local state and cannot travel through settings sync.</summary>
    [Fact]
    public void HostsFilesSettings_AreExcludedFromClusterSync() =>
        Assert.DoesNotContain(
            ClusterSyncedSettingsCatalog.Sections,
            section =>
                section.SectionName == HostsFilesOptions.SectionName
                || section.Keys.Any(key => key.SectionPath == HostsFilesOptions.SectionName)
        );

    // Poll HTTP status to observe asynchronous runtime file reload without a fixed startup delay.
    private static async Task<HostsFileStatus[]> WaitForStatusPathsAsync(
        HttpClient client,
        params string[] paths
    )
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(12));
        while (true)
        {
            HostsFileStatus[] statuses = await client.GetFromJsonAsync<HostsFileStatus[]>(
                Route + "/status",
                timeout.Token
            );
            if (statuses.Select(status => status.Path).SequenceEqual(paths))
                return statuses;

            await Task.Delay(50, timeout.Token);
        }
    }

    // The shared factory suppresses reloads from its settings file to isolate tests.
    // Use the application's normal watcher on a different file for this host.
    private WebApplicationFactory<Program> CreateReloadingHost(
        string runtimePath,
        string lowerPriorityFirst,
        string lowerPrioritySecond
    )
    {
        const string variable = "NINLIL_DNS_SERVER_RUNTIME_SETTINGS_CONFIGURATION_FILE_PATH";
        string previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, runtimePath);
            return factory.CreateSecondHost(builder =>
                builder.ConfigureAppConfiguration(
                    (_, configuration) =>
                        configuration.Sources.Insert(
                            0,
                            new MemoryConfigurationSource
                            {
                                InitialData = new Dictionary<string, string>
                                {
                                    [$"{HostsFilesOptions.SectionName}:Paths:0"] =
                                        lowerPriorityFirst,
                                    [$"{HostsFilesOptions.SectionName}:Paths:1"] =
                                        lowerPrioritySecond,
                                },
                            }
                        )
                )
            );
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    private Task<HttpClient> CreateAuthenticatedClientAsync(
        WebApplicationFactory<Program> host = null
    ) =>
        SignInAsync(
            NinlilDnsWebApplicationFactory.AdminUserName,
            NinlilDnsWebApplicationFactory.AdminPassword,
            host
        );

    private async Task<HttpClient> SignInAsync(
        string userName,
        string password,
        WebApplicationFactory<Program> host = null
    )
    {
        HttpClient client = (host ?? factory).CreateClient();
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(userName, password)
        );
        response.EnsureSuccessStatusCode();
        LoginResponse login = await response.Content.ReadFromJsonAsync<LoginResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            login.AccessToken
        );
        return client;
    }
}
