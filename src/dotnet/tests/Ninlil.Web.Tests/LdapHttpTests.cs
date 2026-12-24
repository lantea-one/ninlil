using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Identity.Ldap;
using Ninlil.Dns.Identity.Options;
using Ninlil.Web.Models;
using Ninlil.Web.Options;

// Define our namespace.
namespace Ninlil.Web.Tests;

/// <summary>
///     Exercises directory configuration and authentication through the Web API. Each case
///     uses the shared SQLite fixture and a second host with a synthetic directory.
/// </summary>
[Collection(WebTestCollection.Name)]
public sealed class LdapHttpTests(NinlilDnsWebApplicationFactory factory)
{
    private const string Settings = "/api/ldap-settings";
    private const string Login = "/api/auth/login";
    private const string DirectoryPassword = "Fixture-Only-Directory-Password246!";
    private const string LocalPassword = "Fixture-Only-Local-Password246!";
    private const string Group = "cn=Ninlil Readers,ou=groups,dc=example,dc=test";
    private const string Template = "uid={username},ou=people,dc=example,dc=test";
    private const string Host = "directory.example.test";

    /// <summary>Stores the configured role by ID in a private settings file.</summary>
    [Fact]
    public async Task Settings_PatchWithValidMapping_PersistsDirectoryConfiguration()
    {
        string path = Path.Combine(Path.GetTempPath(), $"ninlil-ldap-{Guid.NewGuid():N}.json");
        try
        {
            using WebApplicationFactory<Program> app = SecondHost(new(), new(), path);
            using HttpClient admin = Client(app);
            await SetLocalTokenAsync(admin);
            using HttpResponseMessage read = await admin.GetAsync(Settings);
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
            JsonElement defaults = await read.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(defaults.GetProperty("enable").GetBoolean());
            Assert.Equal(636, defaults.GetProperty("port").GetInt32());

            Guid roleId = await ReaderRoleAsync(admin);
            string mapping = $"{roleId}|{Group}";
            using HttpResponseMessage updated = await admin.PatchAsJsonAsync(
                Settings,
                new
                {
                    enable = true,
                    host = Host,
                    port = 1636,
                    userDnTemplate = Template,
                    groupMappings = new[] { mapping },
                }
            );
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using JsonDocument saved = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            JsonElement settings = saved.RootElement.GetProperty("Identity").GetProperty("Ldap");
            Assert.True(settings.GetProperty("Enable").GetBoolean());
            Assert.Equal(Host, settings.GetProperty("Host").GetString());
            Assert.Equal(1636, settings.GetProperty("Port").GetInt32());
            Assert.Equal(Template, settings.GetProperty("UserDnTemplate").GetString());
            Assert.Equal(
                mapping,
                Assert.Single(settings.GetProperty("GroupMappings").EnumerateArray()).GetString()
            );
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Refuses incomplete or invalid LDAP configuration before writing it.</summary>
    [Theory]
    [InlineData("no-mapping")]
    [InlineData("unknown-role")]
    [InlineData("invalid-mapping")]
    [InlineData("url")]
    [InlineData("port")]
    [InlineData("template")]
    public async Task Settings_PatchWithInvalidConfiguration_ReturnsBadRequest(string invalid)
    {
        using WebApplicationFactory<Program> app = SecondHost(new(), new());
        using HttpClient admin = Client(app);
        await SetLocalTokenAsync(admin);
        Guid roleId = await ReaderRoleAsync(admin);
        string[] mappings = invalid switch
        {
            "no-mapping" => [],
            "unknown-role" => [$"{Guid.NewGuid()}|{Group}"],
            "invalid-mapping" => [$"{roleId}|missing-equals-sign"],
            _ => [$"{roleId}|{Group}"],
        };
        using HttpResponseMessage response = await admin.PatchAsJsonAsync(
            Settings,
            new
            {
                enable = true,
                host = invalid == "url" ? $"ldaps://{Host}" : Host,
                port = invalid == "port" ? 65536 : 636,
                userDnTemplate = invalid == "template" ? $"uid=somebody,{Template}" : Template,
                groupMappings = mappings,
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Settings readers can see configuration. A writer must also be an unrestricted administrator.</summary>
    [Theory]
    [InlineData("anonymous", HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized)]
    [InlineData("no-permission", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData("sso-settings", HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    [InlineData("scoped-wildcard", HttpStatusCode.OK, HttpStatusCode.Forbidden)]
    public async Task Settings_PrincipalHasLimitedPermissions_EnforcesReadAndWriteIndependently(
        string caller,
        HttpStatusCode read,
        HttpStatusCode write
    )
    {
        using WebApplicationFactory<Program> app = SecondHost(new(), new());
        using HttpClient client = Client(app);
        if (caller != "anonymous")
        {
            using HttpClient admin = Client(app);
            await SetLocalTokenAsync(admin);
            string name = NewName();
            Guid user = await CreateLocalUserAsync(admin, name, caller == "scoped-wildcard");
            string[] permissions = caller switch
            {
                "sso-settings" => ["ssosettings:read", "ssosettings:write"],
                "scoped-wildcard" => ["*"],
                _ => [],
            };
            foreach (string permission in permissions)
                (
                    await admin.PostAsJsonAsync(
                        $"/api/users/{user}/permissions",
                        new { permission }
                    )
                ).EnsureSuccessStatusCode();
            await SetLocalTokenAsync(client, name, LocalPassword);
        }

        using HttpResponseMessage get = await client.GetAsync(Settings);
        using HttpResponseMessage patch = await client.PatchAsJsonAsync(
            Settings,
            new { enable = false }
        );
        Assert.Equal(read, get.StatusCode);
        Assert.Equal(write, patch.StatusCode);
    }

    /// <summary>Sign-in status advertises LDAP only when the running host can accept directory sign-ins.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SsoStatus_EffectiveDirectoryConfiguration_ReportsOnlyWhetherItIsReady(
        bool enable
    )
    {
        LdapOptions options = ReadyOptions(Guid.NewGuid());
        options.Enable = enable;
        using WebApplicationFactory<Program> app = SecondHost(new(), options);
        using HttpClient client = Client(app);
        JsonElement status = await client.GetFromJsonAsync<JsonElement>("/api/auth/sso");
        Assert.True(status.TryGetProperty("ldapEnabled", out JsonElement ldapEnabled));
        Assert.Equal(enable, ldapEnabled.GetBoolean());
        Assert.False(status.TryGetProperty("host", out _));
        Assert.False(status.TryGetProperty("groupMappings", out _));
    }

    /// <summary>Directory sign-in is unavailable over a plain HTTP connection.</summary>
    [Fact]
    public async Task Login_PlainHttpWithLdapConfigured_RefusesWithoutBinding()
    {
        DirectoryStub directory = new();
        using WebApplicationFactory<Program> app = SecondHost(
            directory,
            ReadyOptions(Guid.NewGuid())
        );
        using HttpClient client = app.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("http://localhost"),
                AllowAutoRedirect = false,
            }
        );
        JsonElement status = await client.GetFromJsonAsync<JsonElement>("/api/auth/sso");
        Assert.True(status.TryGetProperty("ldapEnabled", out JsonElement ldapEnabled));
        Assert.False(ldapEnabled.GetBoolean());
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Login,
            DirectoryCredentials(NewName())
        );
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, directory.BindCount);
    }

    /// <summary>Local credentials stay local. Directory credentials cannot sign in to the local account with the same name.</summary>
    [Fact]
    public async Task Login_DirectoryNameMatchesLocalUser_KeepsAccountsAndPasswordsSeparate()
    {
        using HttpClient seed = Client(factory);
        await SetLocalTokenAsync(seed);
        Guid role = await ReaderRoleAsync(seed);
        DirectoryStub directory = new();
        using WebApplicationFactory<Program> app = SecondHost(directory, ReadyOptions(role));
        using HttpClient client = Client(app);
        string name = NewName();
        Guid localId = await CreateLocalUserAsync(seed, name, false);

        using HttpResponseMessage local = await client.PostAsJsonAsync(
            Login,
            new LoginRequest(name, LocalPassword)
        );
        Assert.Equal(HttpStatusCode.OK, local.StatusCode);
        Assert.Equal(0, directory.BindCount);
        using HttpResponseMessage noFallback = await client.PostAsJsonAsync(
            Login,
            new LoginRequest(name, DirectoryPassword)
        );
        Assert.Equal(HttpStatusCode.Unauthorized, noFallback.StatusCode);
        Assert.Equal(0, directory.BindCount);
        using HttpResponseMessage wrongMode = await client.PostAsJsonAsync(
            Login,
            new
            {
                userName = name,
                password = LocalPassword,
                useLdap = true,
            }
        );
        Assert.Equal(HttpStatusCode.Unauthorized, wrongMode.StatusCode);
        Assert.Equal(1, directory.BindCount);

        LoginResponse signedIn = await SignInDirectoryAsync(client, name);
        SetToken(client, signedIn.AccessToken);
        UserProfileDetail profile = await client.GetFromJsonAsync<UserProfileDetail>(
            "/api/users/me"
        );
        Assert.NotEqual(localId, profile.Id);
        Assert.Equal(2, directory.BindCount);
        Assert.NotNull(signedIn.RefreshToken);
        using HttpResponseMessage allowed = await client.GetAsync(Settings);
        using HttpResponseMessage forbidden = await client.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using HttpResponseMessage reset = await seed.PostAsJsonAsync(
            $"/api/users/{profile.Id}/reset-password",
            new AdminResetPasswordRequest(AdminPasswordResetMode.AutoGenerate)
        );
        Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode);
    }

    /// <summary>Invalid credentials, missing mapped roles and disabled accounts all receive an authentication refusal.</summary>
    [Fact]
    public async Task Login_DirectoryEntryLosesEligibility_ReturnsUnauthorized()
    {
        using HttpClient seed = Client(factory);
        await SetLocalTokenAsync(seed);
        Guid role = await ReaderRoleAsync(seed);
        DirectoryStub directory = new();
        using WebApplicationFactory<Program> app = SecondHost(directory, ReadyOptions(role));
        using HttpClient client = Client(app);
        string name = NewName();
        using HttpResponseMessage invalid = await client.PostAsJsonAsync(
            Login,
            new
            {
                userName = name,
                password = LocalPassword,
                useLdap = true,
            }
        );
        Assert.Equal(HttpStatusCode.Unauthorized, invalid.StatusCode);

        LoginResponse login = await SignInDirectoryAsync(client, name);
        SetToken(client, login.AccessToken);
        UserProfileDetail profile = await client.GetFromJsonAsync<UserProfileDetail>(
            "/api/users/me"
        );
        client.DefaultRequestHeaders.Authorization = null;
        directory.Groups = ["cn=Unmapped,dc=example,dc=test"];
        using HttpResponseMessage unmapped = await client.PostAsJsonAsync(
            Login,
            DirectoryCredentials(name)
        );
        Assert.Equal(HttpStatusCode.Unauthorized, unmapped.StatusCode);
        SetToken(client, login.AccessToken);
        using HttpResponseMessage stale = await client.GetAsync(Settings);
        Assert.False(stale.IsSuccessStatusCode);
        client.DefaultRequestHeaders.Authorization = null;

        directory.Groups = [Group];
        using HttpResponseMessage disable = await seed.PutAsJsonAsync(
            $"/api/users/{profile.Id}",
            new
            {
                email = profile.Email,
                displayName = profile.DisplayName,
                isDisabled = true,
            }
        );
        disable.EnsureSuccessStatusCode();
        using HttpResponseMessage disabled = await client.PostAsJsonAsync(
            Login,
            DirectoryCredentials(name)
        );
        Assert.Equal(HttpStatusCode.Unauthorized, disabled.StatusCode);
        Assert.Equal(4, directory.BindCount);
    }

    /// <summary>A pending LDAP challenge can finish only while the account retains its directory access.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Login_DirectoryUserWithAuthenticator_RechecksAccountBeforeIssuingTokens(
        bool revoke
    )
    {
        using HttpClient seed = Client(factory);
        await SetLocalTokenAsync(seed);
        Guid role = await ReaderRoleAsync(seed);
        DirectoryStub directory = new();
        using WebApplicationFactory<Program> app = SecondHost(directory, ReadyOptions(role));
        using HttpClient client = Client(app);
        string name = NewName();
        SetToken(client, (await SignInDirectoryAsync(client, name)).AccessToken);
        using HttpResponseMessage setup = await client.PostAsync(
            "/api/auth/two-factor/authenticator/setup",
            null
        );
        setup.EnsureSuccessStatusCode();
        string key = (await setup.Content.ReadFromJsonAsync<AuthenticatorSetupResult>()).SharedKey;
        using HttpResponseMessage enroll = await client.PostAsJsonAsync(
            "/api/auth/two-factor/authenticator/enable",
            new TwoFactorCodeRequest(TotpGenerator.GenerateCode(key))
        );
        Assert.Equal(HttpStatusCode.NoContent, enroll.StatusCode);
        client.DefaultRequestHeaders.Authorization = null;

        LoginResponse pending = await SignInDirectoryAsync(client, name);
        Assert.True(pending.RequiresTwoFactor);
        Assert.False(string.IsNullOrWhiteSpace(pending.MfaToken));
        Assert.Null(pending.AccessToken);
        Assert.Null(pending.RefreshToken);
        if (revoke)
        {
            directory.Groups = [];
            using HttpResponseMessage recheck = await client.PostAsJsonAsync(
                Login,
                DirectoryCredentials(name)
            );
            Assert.Equal(HttpStatusCode.Unauthorized, recheck.StatusCode);
        }

        using HttpResponseMessage completed = await client.PostAsJsonAsync(
            "/api/auth/login/two-factor",
            new TwoFactorLoginRequest(
                pending.MfaToken,
                TotpGenerator.GenerateCode(key),
                "Authenticator"
            )
        );
        Assert.Equal(
            revoke ? HttpStatusCode.Unauthorized : HttpStatusCode.OK,
            completed.StatusCode
        );
        if (revoke)
            return;
        LoginResponse final = await completed.Content.ReadFromJsonAsync<LoginResponse>();
        SetToken(client, final.AccessToken);
        using HttpResponseMessage settings = await client.GetAsync(Settings);
        Assert.Equal(HttpStatusCode.OK, settings.StatusCode);
    }

    /// <summary>The directory identity does not establish a verified phone, email or local account confirmation.</summary>
    [Theory]
    [InlineData("account")]
    [InlineData("email")]
    [InlineData("phone")]
    public async Task Login_UnconfirmedDirectoryAccount_RespectsIdentityConfirmationPolicy(
        string policy
    )
    {
        using HttpClient seed = Client(factory);
        await SetLocalTokenAsync(seed);
        Guid role = await ReaderRoleAsync(seed);
        DirectoryStub directory = new();
        using WebApplicationFactory<Program> app = SecondHost(
            directory,
            ReadyOptions(role),
            confirmation: policy
        );
        using HttpClient client = Client(app);
        using HttpResponseMessage result = await client.PostAsJsonAsync(
            Login,
            DirectoryCredentials(NewName())
        );
        Assert.Equal(1, directory.BindCount);
        Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
    }

    private WebApplicationFactory<Program> SecondHost(
        DirectoryStub directory,
        LdapOptions options,
        string runtimePath = null,
        string confirmation = null
    ) =>
        factory.CreateSecondHost(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILdapDirectoryClient>(directory);
                if (confirmation is not null)
                    services.Configure<IdentityOptions>(settings =>
                    {
                        settings.SignIn.RequireConfirmedAccount = confirmation == "account";
                        settings.SignIn.RequireConfirmedEmail = confirmation == "email";
                        settings.SignIn.RequireConfirmedPhoneNumber = confirmation == "phone";
                    });
                services.Configure<LdapOptions>(configured =>
                {
                    configured.Enable = options.Enable;
                    configured.Host = options.Host;
                    configured.Port = options.Port;
                    configured.UserDnTemplate = options.UserDnTemplate;
                    configured.GroupMappings = options.GroupMappings;
                });
                if (runtimePath is not null)
                    services.AddSingleton(
                        new RuntimeConfigurationOptions { ConfigurationFilePath = runtimePath }
                    );
            })
        );

    private static LdapOptions ReadyOptions(Guid role) =>
        new()
        {
            Enable = true,
            Host = Host,
            UserDnTemplate = Template,
            GroupMappings = [$"{role}|{Group}"],
        };

    private static HttpClient Client(WebApplicationFactory<Program> app) =>
        app.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );

    private static string NewName() => $"ldap-test-{Guid.NewGuid():N}";

    private static async Task<Guid> CreateLocalUserAsync(
        HttpClient admin,
        string userName,
        bool restricted
    )
    {
        using HttpResponseMessage create = await admin.PostAsJsonAsync(
            "/api/users",
            new
            {
                userName,
                password = LocalPassword,
                email = $"{userName}@example.test",
                allowedZoneIds = restricted ? Array.Empty<Guid>() : null,
            }
        );
        create.EnsureSuccessStatusCode();
        return (await create.Content.ReadFromJsonAsync<UserSummary>()).Id;
    }

    private static async Task<Guid> ReaderRoleAsync(HttpClient admin)
    {
        using HttpResponseMessage create = await admin.PostAsJsonAsync(
            "/api/roles",
            new CreateRoleRequest(NewName(), "LDAP test reader")
        );
        create.EnsureSuccessStatusCode();
        Guid role = (await create.Content.ReadFromJsonAsync<RoleSummary>()).Id;
        using HttpResponseMessage grant = await admin.PostAsJsonAsync(
            $"/api/roles/{role}/permissions",
            new { permission = "ssosettings:read" }
        );
        grant.EnsureSuccessStatusCode();
        return role;
    }

    private static async Task SetLocalTokenAsync(
        HttpClient client,
        string userName = NinlilDnsWebApplicationFactory.AdminUserName,
        string password = NinlilDnsWebApplicationFactory.AdminPassword
    )
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Login,
            new LoginRequest(userName, password)
        );
        response.EnsureSuccessStatusCode();
        SetToken(client, (await response.Content.ReadFromJsonAsync<LoginResponse>()).AccessToken);
    }

    private static object DirectoryCredentials(string userName) =>
        new
        {
            userName,
            password = DirectoryPassword,
            useLdap = true,
        };

    private static async Task<LoginResponse> SignInDirectoryAsync(
        HttpClient client,
        string userName
    )
    {
        using HttpResponseMessage response = await client.PostAsJsonAsync(
            Login,
            DirectoryCredentials(userName)
        );
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<LoginResponse>();
    }

    private static void SetToken(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    /// <summary>Supplies one password-protected identity and changeable direct groups without a network listener.</summary>
    private sealed class DirectoryStub : ILdapDirectoryClient
    {
        private readonly Guid subject = Guid.NewGuid();

        /// <summary>Group memberships included on the next successful bind.</summary>
        public IReadOnlyList<string> Groups { get; set; } = [Group];

        /// <summary>Tracks calls even when the submitted password is invalid.</summary>
        public int BindCount { get; private set; }

        /// <inheritdoc />
        public Task<LdapDirectoryEntry> BindAsync(
            LdapOptions options,
            string userName,
            string password,
            CancellationToken stoppingToken
        )
        {
            BindCount++;
            return Task.FromResult(
                password == DirectoryPassword ? new LdapDirectoryEntry(subject, Groups) : null
            );
        }
    }
}
