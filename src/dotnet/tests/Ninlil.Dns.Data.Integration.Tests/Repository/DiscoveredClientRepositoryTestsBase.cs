using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>Round-trips client origin and acknowledgement through each storage engine.</summary>
public abstract class DiscoveredClientRepositoryTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Both queries apply the two filters, and paging does not change the count.</summary>
    [Fact]
    public async Task SearchAndCount_ForUnacknowledgedDiscovery_ExcludeOtherClients()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        DnsClientEntity candidate = new() { Origin = DnsClientOriginEnum.Discovered };
        await using (AsyncServiceScope write = database.Services.CreateAsyncScope())
        {
            await write
                .ServiceProvider.GetRequiredService<IDnsClientRepository>()
                .AddRangeAsync([
                    candidate,
                    new() { Origin = DnsClientOriginEnum.Discovered, IsAcknowledged = true },
                    new() { Origin = DnsClientOriginEnum.Manual },
                ]);
            await write.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        IDnsClientRepository repository =
            read.ServiceProvider.GetRequiredService<IDnsClientRepository>();
        DnsClientSearchCriteria criteria = new(
            Origin: DnsClientOriginEnum.Discovered,
            IsAcknowledged: false
        );
        Assert.Equal(1, await repository.CountAsync(criteria));
        DnsClientEntity discovered = Assert.Single(await repository.SearchAsync(criteria, 0, 1));
        Assert.Equal(candidate.Id, discovered.Id);
        Assert.Equal(DnsClientOriginEnum.Discovered, discovered.Origin);
        Assert.False(discovered.IsAcknowledged);
        Assert.Empty(await repository.SearchAsync(criteria, 1, 1));
        Assert.Equal(2, await repository.CountAsync(new(Origin: DnsClientOriginEnum.Discovered)));
        Assert.Equal(1, await repository.CountAsync(new(IsAcknowledged: true)));
    }
}

/// <summary>This class runs <see cref="DiscoveredClientRepositoryTestsBase" /> on SQLite (no Docker).</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteDiscoveredClientRepositoryTests(SqliteEngineFixture fixture)
    : DiscoveredClientRepositoryTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientRepositoryTestsBase" /> on PostgreSQL (Docker).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlDiscoveredClientRepositoryTests(PostgreSqlEngineFixture fixture)
    : DiscoveredClientRepositoryTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientRepositoryTestsBase" /> on MySQL (Docker).</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlDiscoveredClientRepositoryTests(MySqlEngineFixture fixture)
    : DiscoveredClientRepositoryTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientRepositoryTestsBase" /> on SQL Server (Docker).</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerDiscoveredClientRepositoryTests(SqlServerEngineFixture fixture)
    : DiscoveredClientRepositoryTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientRepositoryTestsBase" /> on a MongoDB replica set (Docker).</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbDiscoveredClientRepositoryTests(MongoDbEngineFixture fixture)
    : DiscoveredClientRepositoryTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientRepositoryTestsBase" /> on a standalone MongoDB (Docker).</summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneDiscoveredClientRepositoryTests(
    MongoDbStandaloneEngineFixture fixture
) : DiscoveredClientRepositoryTestsBase(fixture);
