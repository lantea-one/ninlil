using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>Exercises account grant updates and database-side zone pagination through repository scopes.</summary>
public abstract class ZoneGrantRepositoryTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Unrestricted and deny-all grants have distinct persisted values.</summary>
    [Fact]
    public async Task SaveChangesAsync_WithExplicitZoneGrants_PreservesTheirMeaning()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid zoneId = Guid.NewGuid();
        UserEntity user = NewUser();
        user.SetAllowedZoneIds([zoneId]);
        long firstVersion = user.ZoneGrantVersion;
        Assert.True(firstVersion > 0);

        await using (AsyncServiceScope initial = database.Services.CreateAsyncScope())
        {
            await initial.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user);
            await SaveAsync(initial);
        }

        await using (AsyncServiceScope restricted = database.Services.CreateAsyncScope())
        {
            UserEntity saved = await ReadAsync(restricted, user.Id);
            Assert.Equal(new[] { zoneId }, saved.AllowedZoneIds);
            Assert.Equal(firstVersion, saved.ZoneGrantVersion);
            saved.SetAllowedZoneIds([]);
            Assert.True(saved.ZoneGrantVersion > firstVersion);
            restricted.ServiceProvider.GetRequiredService<IUserRepository>().Update(saved);
            await SaveAsync(restricted);
        }

        await using (AsyncServiceScope denyAll = database.Services.CreateAsyncScope())
        {
            UserEntity saved = await ReadAsync(denyAll, user.Id);
            Assert.Empty(saved.AllowedZoneIds);
            saved.SetAllowedZoneIds(null);
            Assert.True(saved.ZoneGrantVersion > firstVersion);
            denyAll.ServiceProvider.GetRequiredService<IUserRepository>().Update(saved);
            await SaveAsync(denyAll);
        }

        await using AsyncServiceScope unrestricted = database.Services.CreateAsyncScope();
        UserEntity unscoped = await ReadAsync(unrestricted, user.Id);
        Assert.Null(unscoped.AllowedZoneIds);
        Assert.True(unscoped.ZoneGrantVersion > firstVersion);
    }

    /// <summary>A sign-in or profile edit that read old grants cannot restore them.</summary>
    [Fact]
    public async Task Update_StaleAccountSnapshot_KeepsTheStoredGrant()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        UserEntity user = NewUser();
        await using (AsyncServiceScope initial = database.Services.CreateAsyncScope())
        {
            await initial.ServiceProvider.GetRequiredService<IUserRepository>().AddAsync(user);
            await SaveAsync(initial);
        }

        await using AsyncServiceScope oldSnapshot = database.Services.CreateAsyncScope();
        UserEntity stale = await ReadAsync(oldSnapshot, user.Id);
        Assert.Null(stale.AllowedZoneIds);
        Assert.Equal(0, stale.ZoneGrantVersion);

        long latestVersion;
        await using (AsyncServiceScope change = database.Services.CreateAsyncScope())
        {
            UserEntity account = await ReadAsync(change, user.Id);
            account.SetAllowedZoneIds([]);
            latestVersion = account.ZoneGrantVersion;
            change.ServiceProvider.GetRequiredService<IUserRepository>().Update(account);
            await SaveAsync(change);
        }

        stale.DisplayName = "$profile";
        oldSnapshot.ServiceProvider.GetRequiredService<IUserRepository>().Update(stale);
        await SaveAsync(oldSnapshot);

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        UserEntity saved = await ReadAsync(read, user.Id);
        Assert.Equal("$profile", saved.DisplayName);
        Assert.Equal(latestVersion, saved.ZoneGrantVersion);
        Assert.NotNull(saved.AllowedZoneIds);
        Assert.Empty(saved.AllowedZoneIds);
    }

    /// <summary>Only the exact observed grant can be replaced, even if two changes share a revision.</summary>
    [Fact]
    public async Task TryApplyZoneGrantsAsync_WithConcurrentGrant_RejectsTheStaleSnapshot()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IUserRepository users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        UserEntity user = NewUser();
        user.DisplayName = "Current profile";
        await users.AddAsync(user);
        await SaveAsync(scope);

        var initial = await users.ReadZoneGrantsAsync(user.Id);
        Assert.NotNull(initial);
        Assert.Equal(0, initial.Value.Version);
        Assert.Null(initial.Value.Ids);
        Guid[] allowed = [Guid.NewGuid(), Guid.NewGuid()];

        Assert.True(await users.TryApplyZoneGrantsAsync(user.Id, allowed, null, 0, 3));
        Assert.False(await users.TryApplyZoneGrantsAsync(user.Id, [], null, 0, 4));
        Assert.True(await users.TryApplyZoneGrantsAsync(user.Id, [], allowed, 3, 3));
        Assert.False(await users.TryApplyZoneGrantsAsync(user.Id, allowed, allowed, 3, 3));

        var after = await users.ReadZoneGrantsAsync(user.Id);
        Assert.NotNull(after);
        Assert.Equal(3, after.Value.Version);
        Assert.Empty(after.Value.Ids);

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        UserEntity persisted = await ReadAsync(read, user.Id);
        Assert.Equal("Current profile", persisted.DisplayName);
        Assert.Empty(persisted.AllowedZoneIds);
    }

    /// <summary>Access filtering precedes the offset and total count, even with a deleted zone ID.</summary>
    [Fact]
    public async Task SearchAllowedAsync_WithMissingAndUnlistedZones_PagesTheGrant()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IZoneRepository zones = scope.ServiceProvider.GetRequiredService<IZoneRepository>();
        ZoneEntity first = NewZone("b.example");
        ZoneEntity last = NewZone("d.example");
        await zones.AddRangeAsync([NewZone("a.example"), first, NewZone("c.example"), last]);
        await SaveAsync(scope);

        Guid[] ids = [last.Id, Guid.NewGuid(), first.Id];
        Assert.Equal(2, await zones.CountAllowedAsync(ids));
        Assert.Equal(first.Id, Assert.Single(await zones.SearchAllowedAsync(ids, 0, 1)).Id);
        Assert.Equal(last.Id, Assert.Single(await zones.SearchAllowedAsync(ids, 1, 1)).Id);
        Assert.Empty(await zones.SearchAllowedAsync(ids, 2, 1));
        Assert.Empty(await zones.SearchAllowedAsync([], 0, 1));
        Assert.Equal(0, await zones.CountAllowedAsync([]));
    }

    private static UserEntity NewUser() =>
        new()
        {
            Id = Guid.NewGuid(),
            UserName = "operator",
            NormalizedUserName = "OPERATOR",
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

    private static ZoneEntity NewZone(string name) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Type = ZoneTypeEnum.Primary,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

    private static Task<UserEntity> ReadAsync(AsyncServiceScope scope, Guid id) =>
        scope.ServiceProvider.GetRequiredService<IUserRepository>().GetByIdAsync(id);

    private static Task SaveAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
}

/// <summary>Verifies zone grant persistence and filtering on Sqlite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteZoneGrantRepositoryTests(SqliteEngineFixture fixture)
    : ZoneGrantRepositoryTestsBase(fixture);

/// <summary>Verifies zone grant persistence and filtering on PostgreSql.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlZoneGrantRepositoryTests(PostgreSqlEngineFixture fixture)
    : ZoneGrantRepositoryTestsBase(fixture);

/// <summary>Verifies zone grant persistence and filtering on MySql.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlZoneGrantRepositoryTests(MySqlEngineFixture fixture)
    : ZoneGrantRepositoryTestsBase(fixture);

/// <summary>Verifies zone grant persistence and filtering on SqlServer.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerZoneGrantRepositoryTests(SqlServerEngineFixture fixture)
    : ZoneGrantRepositoryTestsBase(fixture);

/// <summary>Verifies zone grant persistence and filtering on MongoDb.</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbZoneGrantRepositoryTests(MongoDbEngineFixture fixture)
    : ZoneGrantRepositoryTestsBase(fixture);
