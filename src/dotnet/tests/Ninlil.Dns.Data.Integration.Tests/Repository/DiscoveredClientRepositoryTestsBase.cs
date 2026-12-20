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

    /// <summary>Exercises separate scopes loading a stale edit and acknowledging the same client.</summary>
    [Fact]
    public async Task Update_AfterAnotherScopeAcknowledges_PreservesBothChanges()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        DnsClientEntity candidate = new()
        {
            Origin = DnsClientOriginEnum.Discovered,
            DisplayName = "Original",
            Comments = "Original note",
        };
        await using (AsyncServiceScope seed = database.Services.CreateAsyncScope())
        {
            await seed
                .ServiceProvider.GetRequiredService<IDnsClientRepository>()
                .AddAsync(candidate);
            await seed.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using AsyncServiceScope edit = database.Services.CreateAsyncScope();
        IDnsClientRepository edits =
            edit.ServiceProvider.GetRequiredService<IDnsClientRepository>();
        DnsClientEntity stale = await edits.GetByIdAsync(candidate.Id);
        Assert.False(stale.IsAcknowledged);

        await using (AsyncServiceScope confirm = database.Services.CreateAsyncScope())
        {
            IServiceProvider services = confirm.ServiceProvider;
            IDnsClientRepository clients = services.GetRequiredService<IDnsClientRepository>();
            Assert.False((await clients.GetByIdAsync(candidate.Id)).IsAcknowledged);
            await using (AsyncServiceScope concurrent = database.Services.CreateAsyncScope())
            {
                IDnsClientRepository concurrentClients =
                    concurrent.ServiceProvider.GetRequiredService<IDnsClientRepository>();
                DnsClientEntity renamed = await concurrentClients.GetByIdAsync(candidate.Id);
                renamed.DisplayName = "Concurrent rename";
                concurrentClients.Update(renamed);
                await concurrent
                    .ServiceProvider.GetRequiredService<IUnitOfWork>()
                    .SaveChangesAsync();
            }

            await services
                .GetRequiredService<IDnsClientAcknowledgement>()
                .AcknowledgeAsync(candidate.Id);
        }

        await using (AsyncServiceScope verify = database.Services.CreateAsyncScope())
        {
            IDnsClientRepository clients =
                verify.ServiceProvider.GetRequiredService<IDnsClientRepository>();
            DnsClientEntity acknowledged = await clients.GetByIdAsync(candidate.Id);
            Assert.True(acknowledged.IsAcknowledged);
            Assert.Equal("Concurrent rename", acknowledged.DisplayName);
        }

        stale.DisplayName = "Edited";
        stale.Comments = null;
        edits.Update(stale);
        await edit.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        DnsClientEntity current = await read
            .ServiceProvider.GetRequiredService<IDnsClientRepository>()
            .GetByIdAsync(candidate.Id);
        Assert.True(current.IsAcknowledged);
        Assert.Equal("Edited", current.DisplayName);
        Assert.Null(current.Comments);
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
