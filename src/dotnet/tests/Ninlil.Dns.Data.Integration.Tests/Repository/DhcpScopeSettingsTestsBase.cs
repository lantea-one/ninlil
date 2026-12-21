using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>
///     Exercises DHCP scope settings through fresh repository scopes on each relational
///     engine and on standalone and replica-set MongoDB.
/// </summary>
public abstract class DhcpScopeSettingsTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Reads the configured host-name conflict policy through a fresh repository scope.</summary>
    [Fact]
    public async Task SaveChangesAsync_WithAppendSuffix_RoundTripsHostNameConflictPolicy()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        DhcpScopeEntity scope = new()
        {
            Id = Guid.NewGuid(),
            Name = "suffix",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            RangeStartAddress = "192.0.2.10",
            RangeEndAddress = "192.0.2.200",
            SubnetPrefixLength = 24,
            HostNameConflictPolicy = DhcpHostNameConflictPolicyEnum.AppendSuffix,
        };
        await using (AsyncServiceScope seed = database.Services.CreateAsyncScope())
        {
            await seed.ServiceProvider.GetRequiredService<IDhcpScopeRepository>().AddAsync(scope);
            await seed.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        DhcpScopeEntity loaded = await read
            .ServiceProvider.GetRequiredService<IDhcpScopeRepository>()
            .GetByIdAsync(scope.Id);
        Assert.Equal(DhcpHostNameConflictPolicyEnum.AppendSuffix, loaded.HostNameConflictPolicy);
    }

    /// <summary>Fresh repository scopes must read both the address list and the admission policy.</summary>
    [Fact]
    public async Task SaveChangesAsync_WithExcludedRangesAndKnownClientsOnly_RoundTripsBothSettings()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        DhcpScopeEntity scope = new()
        {
            Id = Guid.NewGuid(),
            Name = "restricted",
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ProtocolVersion = InternetProtocolVersionEnum.IPv4,
            RangeStartAddress = "192.0.2.10",
            RangeEndAddress = "192.0.2.200",
            SubnetPrefixLength = 24,
            ExcludedRanges = ["192.0.2.12", "192.0.2.30-192.0.2.39"],
            KnownClientsOnly = true,
        };
        await using (AsyncServiceScope seed = database.Services.CreateAsyncScope())
        {
            await seed.ServiceProvider.GetRequiredService<IDhcpScopeRepository>().AddAsync(scope);
            await seed.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        await using (AsyncServiceScope read = database.Services.CreateAsyncScope())
        {
            IDhcpScopeRepository repository =
                read.ServiceProvider.GetRequiredService<IDhcpScopeRepository>();
            DhcpScopeEntity loaded = await repository.GetByIdAsync(scope.Id);
            Assert.True(loaded.KnownClientsOnly);
            Assert.Equal(new[] { "192.0.2.12", "192.0.2.30-192.0.2.39" }, loaded.ExcludedRanges);
            loaded.ExcludedRanges.RemoveAt(0);
            loaded.KnownClientsOnly = false;
            repository.Update(loaded);
            await read.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        await using AsyncServiceScope verify = database.Services.CreateAsyncScope();
        DhcpScopeEntity changed = await verify
            .ServiceProvider.GetRequiredService<IDhcpScopeRepository>()
            .GetByIdAsync(scope.Id);
        Assert.False(changed.KnownClientsOnly);
        Assert.Equal("192.0.2.30-192.0.2.39", Assert.Single(changed.ExcludedRanges));
    }
}

/// <summary>This class runs <see cref="DhcpScopeSettingsTestsBase" /> on SQLite (no Docker).</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteDhcpScopeSettingsTests(SqliteEngineFixture fixture)
    : DhcpScopeSettingsTestsBase(fixture);

/// <summary>This class runs <see cref="DhcpScopeSettingsTestsBase" /> on PostgreSQL (Docker).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlDhcpScopeSettingsTests(PostgreSqlEngineFixture fixture)
    : DhcpScopeSettingsTestsBase(fixture);

/// <summary>This class runs <see cref="DhcpScopeSettingsTestsBase" /> on MySQL (Docker).</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlDhcpScopeSettingsTests(MySqlEngineFixture fixture)
    : DhcpScopeSettingsTestsBase(fixture);

/// <summary>This class runs <see cref="DhcpScopeSettingsTestsBase" /> on SQL Server (Docker).</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerDhcpScopeSettingsTests(SqlServerEngineFixture fixture)
    : DhcpScopeSettingsTestsBase(fixture);

/// <summary>This class runs <see cref="DhcpScopeSettingsTestsBase" /> on a MongoDB replica set (Docker).</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbDhcpScopeSettingsTests(MongoDbEngineFixture fixture)
    : DhcpScopeSettingsTestsBase(fixture);

/// <summary>This class runs <see cref="DhcpScopeSettingsTestsBase" /> on a standalone MongoDB (Docker).</summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneDhcpScopeSettingsTests(MongoDbStandaloneEngineFixture fixture)
    : DhcpScopeSettingsTestsBase(fixture);
