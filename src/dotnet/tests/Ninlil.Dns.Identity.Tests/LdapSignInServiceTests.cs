using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.EntityFrameworkCore.Extension;
using Ninlil.Dns.Data.EntityFrameworkCore.Repository;
using Ninlil.Dns.Identity.Authentication;
using Ninlil.Dns.Identity.Claims;
using Ninlil.Dns.Identity.Ldap;
using Ninlil.Dns.Identity.Options;
using Ninlil.Dns.Identity.Token;

// Define our namespace.
namespace Ninlil.Dns.Identity.Tests;

/// <summary>
///     Exercises directory account provisioning through SQLite and real identity token services.
///     A synthetic directory supplies a stable entry ID and direct memberships for each bind.
/// </summary>
public sealed class LdapSignInServiceTests : IDisposable
{
    private const string Group = "cn=dns-admin,ou=groups,dc=example,dc=test";
    private const string Password = "Test directory password";
    private readonly string databasePath = Path.Combine(
        Path.GetTempPath(),
        $"ninlil-ldap-{Guid.NewGuid():N}.sqlite3"
    );
    private readonly ServiceProvider services;
    private readonly DirectoryStub directory = new();
    private readonly ChangeLog changes = new();
    private readonly Guid roleId = Guid.NewGuid();
    private readonly LdapOptions settings;
    private readonly TestOptions monitor;

    /// <summary>Creates a private account database and an LDAP configuration with one mapped role.</summary>
    public LdapSignInServiceTests()
    {
        DbContextOptionsBuilder<NinlilDnsContext> builder = new();
        builder.UseNinlilDnsSqlite($"Data Source={databasePath}");
        settings = new()
        {
            Enable = true,
            Host = "ldap.example.test",
            UserDnTemplate = "uid={username},ou=people,dc=example,dc=test",
            GroupMappings = [$"{roleId:D}|{Group}"],
        };
        ServiceCollection collection = new();
        collection.AddScoped(_ => new NinlilDnsContext(builder.Options));
        collection.AddScoped<IUserRepository, UserRepository>();
        collection.AddScoped<IRoleRepository, RoleRepository>();
        collection.AddScoped<ISessionRepository, SessionRepository>();
        collection.AddScoped<IUnitOfWork, EntityFrameworkUnitOfWork>();
        collection.AddScoped<
            IUnitOfWorkTransactionFactory,
            EntityFrameworkUnitOfWorkTransactionFactory
        >();
        collection.AddScoped<IUserClaimsBuilder, UserClaimsBuilder>();
        monitor = new(settings);
        collection.AddSingleton<IOptionsMonitor<LdapOptions>>(monitor);
        collection.AddSingleton<ILdapDirectoryClient>(directory);
        collection.AddSingleton<ILdapAccountChangeNotifier>(changes);
        collection.AddSingleton<IAccessTokenRevalidator, AccessTokenRevalidator>();
        collection.AddSingleton(TimeProvider.System);
        collection.AddSingleton<IOptions<JwtOptions>>(
            Microsoft.Extensions.Options.Options.Create(
                new JwtOptions { SigningKey = new string('s', 64) }
            )
        );
        collection.AddScoped<IJwtTokenService, JwtTokenService>();
        collection.AddScoped<LdapSignInService>();
        services = collection.BuildServiceProvider();
        using IServiceScope scope = services.CreateScope();
        NinlilDnsContext context = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        context.Database.EnsureCreated();
        context.Roles.Add(
            new RoleEntity
            {
                Id = roleId,
                Name = "directory-read",
                NormalizedName = "DIRECTORY-READ",
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        context.SaveChanges();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        services.Dispose();
        TemporaryFiles.DeleteSqliteDatabase(databasePath);
    }

    /// <summary>A matching directory name cannot acquire a local account or any of its privileges.</summary>
    [Fact]
    public async Task AuthenticateAsync_LocalNameCollision_ProvisionsIndependentPasswordlessAccount()
    {
        using IServiceScope scope = services.CreateScope();
        NinlilDnsContext context = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        UserEntity local = new()
        {
            Id = Guid.NewGuid(),
            UserName = "sam",
            NormalizedUserName = "SAM",
            Email = "sam@example.test",
            PasswordHash = "local",
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };
        context.Users.Add(local);
        await context.SaveChangesAsync();

        UserEntity user = await LoginAsync("sam");
        Assert.NotNull(user);
        Assert.NotEqual(local.Id, user.Id);
        Assert.NotEqual(local.UserName, user.UserName);
        Assert.Equal("sam", user.DisplayName);
        Assert.Equal("Ldap", user.ExternalIdentityProvider);
        Assert.Null(user.PasswordHash);
        Assert.False(user.EmailConfirmed);
        Assert.EndsWith("@ldap.invalid", user.Email);
        Assert.Equal(
            [roleId],
            (await new UserRepository(context).ListRolesAsync(user.Id)).Select(role => role.Id)
        );
        Assert.Empty(await new UserRepository(context).ListRolesAsync(local.Id));
        Assert.Equal([user.Id], changes.Users);
    }

    /// <summary>Renaming the directory login preserves the account. Another server or entry receives a separate identity.</summary>
    [Fact]
    public async Task AuthenticateAsync_EntryIdentity_IsScopedToDirectoryAuthority()
    {
        UserEntity first = await LoginAsync("before");
        Assert.NotNull(first);
        settings.Host = "LDAP.EXAMPLE.TEST.";
        UserEntity renamed = await LoginAsync("after");
        Assert.Equal(first.Id, renamed.Id);
        settings.Port = 1636;
        Assert.NotEqual(first.Id, (await LoginAsync("before")).Id);
        settings.Port = 636;
        directory.Id = Guid.NewGuid();
        Assert.NotEqual(first.Id, (await LoginAsync("before")).Id);
        Assert.Equal(3, changes.Users.Count);
    }

    /// <summary>Direct group comparisons are case-insensitive and require the whole distinguished name.</summary>
    [Fact]
    public async Task AuthenticateAsync_GroupOutsideMappingOrMissingRole_DeniesFirstProvision()
    {
        directory.Groups = ["cn=dns-admin,ou=elsewhere,dc=example,dc=test"];
        Assert.Null(await LoginAsync());
        directory.Groups = [Group.ToUpperInvariant()];
        settings.GroupMappings = [$"{Guid.NewGuid():D}|{Group}"];
        Assert.Null(await LoginAsync());
        using IServiceScope scope = services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IUserRepository>().ListAsync());

        settings.GroupMappings = [$"{roleId:D}|{Group}"];
        Assert.NotNull(await LoginAsync());
        Assert.Single(changes.Users);
    }

    /// <summary>Invalid inputs or a disabled configuration do not send credentials to the directory.</summary>
    [Theory]
    [InlineData(false, "sam", "password")]
    [InlineData(true, "sam", "")]
    [InlineData(true, "sam,ou=other", "password")]
    public async Task AuthenticateAsync_InvalidRequest_DeniesBeforeBind(
        bool enabled,
        string name,
        string password
    )
    {
        settings.Enable = enabled;
        Assert.Null(await LoginAsync(name, password));
        Assert.Equal(0, directory.Calls);
    }

    /// <summary>Local lockout and disablement still apply after a successful directory bind.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AuthenticateAsync_LocallyBlockedUser_DeniesAfterValidBind(bool disabled)
    {
        UserEntity user = await LoginAsync();
        Assert.NotNull(user);
        using IServiceScope scope = services.CreateScope();
        NinlilDnsContext context = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        UserEntity account = await context.Users.SingleAsync();
        account.IsDisabled = disabled;
        account.LockoutEnabled = !disabled;
        account.LockoutEndUtc = DateTimeOffset.UtcNow.AddHours(1);
        await context.SaveChangesAsync();
        Assert.Null(await LoginAsync());
        Assert.Equal(2, directory.Calls);
        Assert.Single(changes.Users);
    }

    /// <summary>Removing the last mapped role invalidates a warm access token and an active refresh session.</summary>
    [Fact]
    public async Task AuthenticateAsync_LastGroupRemoved_RevokesTokensAndPreservesDirectGrants()
    {
        UserEntity user = await LoginAsync();
        Assert.NotNull(user);
        Guid zone = Guid.NewGuid();
        using IServiceScope scope = services.CreateScope();
        IUserRepository users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        UserEntity account = await users.GetByIdAsync(user.Id);
        account.SetAllowedZoneIds([zone]);
        users.Update(account);
        await users.AddClaimsAsync(user.Id, [(NinlilDnsClaimTypes.Permission, "zones:read")]);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        IJwtTokenService tokens = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        RefreshTokenResult refresh = await tokens.CreateRefreshTokenAsync(
            user.Id,
            "127.0.0.1",
            "Test",
            true
        );
        AccessTokenResult access = await tokens.CreateAccessTokenAsync(account);
        ClaimsPrincipal principal = new(
            new ClaimsIdentity(
                new JwtSecurityTokenHandler().ReadJwtToken(access.AccessToken).Claims,
                "Bearer"
            )
        );
        IAccessTokenRevalidator validator = services.GetRequiredService<IAccessTokenRevalidator>();
        Assert.True(await validator.RevalidateAsync(principal));
        Assert.NotNull(await LoginAsync());
        Assert.NotNull(await tokens.ValidateRefreshTokenAsync(refresh.RefreshToken));
        Assert.Single(changes.Users);

        directory.Groups = [];
        Assert.Null(await LoginAsync());
        Assert.False(await validator.RevalidateAsync(principal));
        using IServiceScope verify = services.CreateScope();
        IJwtTokenService currentTokens =
            verify.ServiceProvider.GetRequiredService<IJwtTokenService>();
        Assert.Null(await currentTokens.ValidateRefreshTokenAsync(refresh.RefreshToken));
        IUserRepository accounts = verify.ServiceProvider.GetRequiredService<IUserRepository>();
        Assert.Empty(await accounts.ListRolesAsync(user.Id));
        Assert.Equal(
            "zones:read",
            Assert.Single(await accounts.ListClaimsAsync(user.Id)).ClaimValue
        );
        Assert.Equal([zone], (await accounts.GetByIdAsync(user.Id)).AllowedZoneIds);
        Assert.Equal([user.Id, user.Id], changes.Users);
    }

    /// <summary>Changing group membership replaces stored roles and invalidates previously issued credentials.</summary>
    [Fact]
    public async Task AuthenticateAsync_MembershipReplaced_SignsInWithOnlyTheNewRole()
    {
        UserEntity first = await LoginAsync();
        Assert.NotNull(first);
        string initialStamp = first.SecurityStamp;
        Guid replacement = Guid.NewGuid();
        using IServiceScope scope = services.CreateScope();
        NinlilDnsContext context = scope.ServiceProvider.GetRequiredService<NinlilDnsContext>();
        context.Roles.Add(
            new RoleEntity
            {
                Id = replacement,
                Name = "other",
                NormalizedName = "OTHER",
                CreatedAtUtc = DateTimeOffset.UtcNow,
            }
        );
        await context.SaveChangesAsync();
        settings.GroupMappings = [$"{replacement:D}|{Group}"];
        UserEntity next = await LoginAsync();
        Assert.Equal(first.Id, next.Id);
        Assert.NotEqual(initialStamp, next.SecurityStamp);
        IUserRepository users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        Assert.Equal(replacement, Assert.Single(await users.ListRolesAsync(next.Id)).Id);
        Assert.Equal([first.Id, first.Id], changes.Users);
    }

    /// <summary>Invalid credentials cannot trigger role changes for an existing account.</summary>
    [Fact]
    public async Task AuthenticateAsync_BindRefused_PreservesExistingMembershipAndSession()
    {
        UserEntity first = await LoginAsync();
        Assert.NotNull(first);
        directory.Groups = [];
        Assert.Null(await LoginAsync(password: "wrong"));
        using IServiceScope scope = services.CreateScope();
        IUserRepository users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        Assert.Equal(first.SecurityStamp, (await users.GetByIdAsync(first.Id)).SecurityStamp);
        Assert.Equal(roleId, Assert.Single(await users.ListRolesAsync(first.Id)).Id);
        Assert.Single(changes.Users);
    }

    /// <summary>Overlapping first logins for a single directory identity resolve to one local account.</summary>
    [Fact]
    public async Task AuthenticateAsync_ConcurrentFirstBinds_ShareOneAccount()
    {
        Task<UserEntity>[] attempts = Enumerable
            .Range(0, 4)
            .Select(_ => Task.Run(() => LoginAsync()))
            .ToArray();
        UserEntity[] results = await Task.WhenAll(attempts);
        Assert.All(results, user => Assert.NotNull(user));
        Assert.Single(results.Select(user => user.Id).Distinct());
        Assert.Single(changes.Users);
    }

    /// <summary>A configuration reload during the bind prevents provisioning with the former mapping.</summary>
    [Fact]
    public async Task AuthenticateAsync_SettingsReplacedDuringBind_DeniesBeforeProvisioning()
    {
        directory.AfterRead = _ =>
        {
            monitor.CurrentValue = new LdapOptions();
            return Task.CompletedTask;
        };
        Assert.Null(await LoginAsync());
        using IServiceScope scope = services.CreateScope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<IUserRepository>().ListAsync());
        Assert.Empty(changes.Users);
    }

    /// <summary>A delayed bind cannot restore privileges removed through another name for the same entry.</summary>
    [Theory]
    [InlineData("sam")]
    [InlineData("samantha")]
    public async Task AuthenticateAsync_OverlappingBinds_CannotRestoreRemovedGroups(string alias)
    {
        UserEntity account = await LoginAsync();
        TaskCompletionSource captured = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        directory.AfterRead = call =>
        {
            if (call != 2)
                return Task.CompletedTask;
            captured.SetResult();
            return release.Task;
        };

        Task<UserEntity> earlier = LoginAsync();
        try
        {
            await captured.Task.WaitAsync(TimeSpan.FromSeconds(10));
            directory.Groups = [];
            Assert.Null(await LoginAsync(alias).WaitAsync(TimeSpan.FromSeconds(10)));
        }
        finally
        {
            release.TrySetResult();
        }
        Assert.Null(await earlier);
        using IServiceScope scope = services.CreateScope();
        IUserRepository users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        Assert.Empty(await users.ListRolesAsync(account.Id));
        Assert.Equal([account.Id, account.Id], changes.Users);
    }

    private async Task<UserEntity> LoginAsync(string name = "sam", string password = Password)
    {
        using IServiceScope scope = services.CreateScope();
        return await scope
            .ServiceProvider.GetRequiredService<LdapSignInService>()
            .AuthenticateAsync(name, password, CancellationToken.None);
    }

    /// <summary>Serves the directory configuration under test.</summary>
    private sealed class TestOptions(LdapOptions value) : IOptionsMonitor<LdapOptions>
    {
        public LdapOptions CurrentValue { get; set; } = value;

        public LdapOptions Get(string name) => CurrentValue;

        public IDisposable OnChange(Action<LdapOptions, string> listener) => null;
    }

    /// <summary>Supplies the bound object's immutable ID and current group DNs without retaining submitted credentials.</summary>
    private sealed class DirectoryStub : ILdapDirectoryClient
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public IReadOnlyList<string> Groups { get; set; } = [Group];
        private int calls;
        public int Calls => calls;
        public Func<int, Task> AfterRead { get; set; }

        public async Task<LdapDirectoryEntry> BindAsync(
            LdapOptions options,
            string userName,
            string password,
            CancellationToken stoppingToken
        )
        {
            int call = Interlocked.Increment(ref calls);
            LdapDirectoryEntry result =
                password == Password ? new LdapDirectoryEntry(Id, Groups) : null;
            if (AfterRead is not null)
                await AfterRead(call);
            return result;
        }
    }

    /// <summary>Records notifications emitted after account and role changes commit.</summary>
    private sealed class ChangeLog : ILdapAccountChangeNotifier
    {
        public List<Guid> Users { get; } = [];

        public void Changed(Guid userId) => Users.Add(userId);
    }
}
