using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Data.MongoDb;
using Ninlil.Dns.Data.MongoDb.Maintenance;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>
///     Verifies persisted secure-update settings and name claims in a fresh database on each
///     storage engine.
/// </summary>
public abstract class SecureDynamicUpdateRepositoryTestsBase(EngineFixtureBase fixture)
{
    private const string Principal = "host/client.example@EXAMPLE.TEST";

    /// <summary>
    ///     A fresh scope loads the four persisted secure-update settings.
    /// </summary>
    [Fact]
    public async Task FindByNameAsync_AfterSavingSecureUpdateSettings_RoundTripsAllSettings()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        ZoneEntity zone = CreateZone("example.test");
        zone.GssUpdateEnabled = true;
        zone.GssUpdatePrincipals = [Principal, "host/other.example@EXAMPLE.TEST"];
        zone.GssUpdateProxyPrincipals = ["dhcp/server.example@EXAMPLE.TEST"];
        zone.UnsignedUpdateNetworks = ["192.0.2.0/24", "2001:db8::/32"];
        await SeedZonesAsync(database, zone);

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        ZoneEntity read = await Zones(scope).FindByNameAsync(zone.Name);

        Assert.True(read.GssUpdateEnabled);
        Assert.Equal(zone.GssUpdatePrincipals, read.GssUpdatePrincipals);
        Assert.Equal(zone.GssUpdateProxyPrincipals, read.GssUpdateProxyPrincipals);
        Assert.Equal(zone.UnsignedUpdateNetworks, read.UnsignedUpdateNetworks);
    }

    /// <summary>
    ///     Claims use the canonical DNS name and keep the first claim's identity and UTC time.
    /// </summary>
    [Fact]
    public async Task SetAsync_SamePrincipalKeepsTheClaimAndDifferentPrincipalConflicts()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        ZoneEntity zone = CreateZone("example.test");
        await SeedZonesAsync(database, zone);
        DnsNameOwnerEntity initial = NewOwner(zone, "Client.Example.Test.");

        await using (AsyncServiceScope seed = database.Services.CreateAsyncScope())
        {
            await Owners(seed).SetAsync(initial);
            await SaveAsync(seed);
        }

        await using (AsyncServiceScope retry = database.Services.CreateAsyncScope())
        {
            DnsNameOwnerEntity replacement = NewOwner(zone, "client.example.test");
            replacement.CreatedAtUtc = initial.CreatedAtUtc.AddHours(1);
            await Owners(retry).SetAsync(replacement);
            await SaveAsync(retry);
        }

        await using (AsyncServiceScope conflict = database.Services.CreateAsyncScope())
        {
            DnsNameOwnerEntity replacement = NewOwner(zone, "client.example.test");
            replacement.Principal = Principal.ToLowerInvariant();
            await Assert.ThrowsAsync<ConflictException>(async () =>
            {
                await Owners(conflict).SetAsync(replacement);
                await SaveAsync(conflict);
            });
        }

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        DnsNameOwnerEntity owner = await Owners(scope).GetAsync(zone.Id, "CLIENT.example.test.");

        Assert.NotNull(owner);
        Assert.Equal(initial.Id, owner.Id);
        Assert.Equal(zone.Id, owner.ZoneId);
        Assert.Equal("client.example.test", owner.Name);
        Assert.Equal(Principal, owner.Principal);
        Assert.Equal(initial.CreatedAtUtc, owner.CreatedAtUtc);
    }

    /// <summary>
    ///     The database rejects two rows at the same canonical name in the same zone.
    /// </summary>
    [Fact]
    public async Task SaveChangesAsync_DuplicateNameWithinTheZone_ThrowsConflict()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        ZoneEntity zone = CreateZone("example.test");
        await SeedZonesAsync(database, zone);

        await using (AsyncServiceScope seed = database.Services.CreateAsyncScope())
        {
            await Owners(seed).AddAsync(NewOwner(zone, "Client.Example.Test."));
            await SaveAsync(seed);
        }

        await using AsyncServiceScope duplicate = database.Services.CreateAsyncScope();
        await Owners(duplicate).AddAsync(NewOwner(zone, "client.example.test"));
        await Assert.ThrowsAsync<ConflictException>(() => SaveAsync(duplicate));
    }

    /// <summary>
    ///     Deleting a claim by name uses canonical DNS comparison and leaves other claims alone.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_CanonicalNameMatch_DeletesOnlyThatClaim()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        ZoneEntity zone = CreateZone("example.test");
        await SeedZonesAsync(database, zone);
        await SeedOwnersAsync(
            database,
            NewOwner(zone, "a.example.test"),
            NewOwner(zone, "b.example.test")
        );

        await using (AsyncServiceScope scope = database.Services.CreateAsyncScope())
        {
            await Owners(scope).DeleteAsync(zone.Id, "A.Example.Test.");
            await SaveAsync(scope);
        }

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        Assert.Null(await Owners(read).GetAsync(zone.Id, "a.example.test"));
        Assert.NotNull(await Owners(read).GetAsync(zone.Id, "b.example.test"));
    }

    /// <summary>
    ///     Zone-scoped deletion only removes claims in the target zone, including when a name
    ///     also has a claim in another zone.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_WhenClearingClaimsOrDeletingTheZone_LeavesOtherZonesAlone(
        bool deleteZone
    )
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        ZoneEntity parent = CreateZone("example.test");
        ZoneEntity child = CreateZone("child.example.test");
        await SeedZonesAsync(database, parent, child);
        await SeedOwnersAsync(
            database,
            NewOwner(parent, child.Name),
            NewOwner(parent, "a.example.test"),
            NewOwner(child, child.Name)
        );

        await using (AsyncServiceScope scope = database.Services.CreateAsyncScope())
        {
            if (deleteZone)
                Zones(scope).Remove(await Zones(scope).GetByIdAsync(parent.Id));
            else
                await Owners(scope).DeleteByZoneIdAsync(parent.Id);

            await SaveAsync(scope);
        }

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        Assert.Null(await Owners(read).GetAsync(parent.Id, child.Name));
        Assert.Null(await Owners(read).GetAsync(parent.Id, "a.example.test"));
        Assert.NotNull(await Owners(read).GetAsync(child.Id, child.Name));
        Assert.Equal(!deleteZone, await Zones(read).GetByIdAsync(parent.Id) is not null);
    }

    private static ZoneEntity CreateZone(string name) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Type = ZoneTypeEnum.Primary,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

    private static DnsNameOwnerEntity NewOwner(ZoneEntity zone, string name) =>
        new()
        {
            Id = Guid.NewGuid(),
            ZoneId = zone.Id,
            Name = name,
            Principal = Principal,
            CreatedAtUtc = new DateTimeOffset(2026, 10, 15, 8, 30, 15, 123, TimeSpan.Zero),
        };

    private static IZoneRepository Zones(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IZoneRepository>();

    private static IDnsNameOwnerRepository Owners(AsyncServiceScope scope)
    {
        IDnsNameOwnerRepository repository =
            scope.ServiceProvider.GetService<IDnsNameOwnerRepository>();
        Assert.NotNull(repository);
        return repository;
    }

    private static Task SaveAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

    private static async Task SeedZonesAsync(EngineDatabase database, params ZoneEntity[] zones)
    {
        if (database.Services.GetService<NinlilDnsMongoContext>() is { } context)
            await MongoIndexCatalog.EnsureAsync(context, NullLogger.Instance);

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        await Zones(scope).AddRangeAsync(zones);
        await SaveAsync(scope);
    }

    private static async Task SeedOwnersAsync(
        EngineDatabase database,
        params DnsNameOwnerEntity[] owners
    )
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        await Owners(scope).AddRangeAsync(owners);
        await SaveAsync(scope);
    }
}

/// <summary>
///     Runs <see cref="SecureDynamicUpdateRepositoryTestsBase" /> against SQLite.
/// </summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteSecureDynamicUpdateRepositoryTests(SqliteEngineFixture fixture)
    : SecureDynamicUpdateRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="SecureDynamicUpdateRepositoryTestsBase" /> against PostgreSQL.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlSecureDynamicUpdateRepositoryTests(PostgreSqlEngineFixture fixture)
    : SecureDynamicUpdateRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="SecureDynamicUpdateRepositoryTestsBase" /> against MySQL.
/// </summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlSecureDynamicUpdateRepositoryTests(MySqlEngineFixture fixture)
    : SecureDynamicUpdateRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="SecureDynamicUpdateRepositoryTestsBase" /> against SQL Server.
/// </summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerSecureDynamicUpdateRepositoryTests(SqlServerEngineFixture fixture)
    : SecureDynamicUpdateRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="SecureDynamicUpdateRepositoryTestsBase" /> against MongoDB on a replica set.
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbSecureDynamicUpdateRepositoryTests(MongoDbEngineFixture fixture)
    : SecureDynamicUpdateRepositoryTestsBase(fixture);

/// <summary>
///     Runs <see cref="SecureDynamicUpdateRepositoryTestsBase" /> against standalone MongoDB.
/// </summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneSecureDynamicUpdateRepositoryTests(
    MongoDbStandaloneEngineFixture fixture
) : SecureDynamicUpdateRepositoryTestsBase(fixture);
