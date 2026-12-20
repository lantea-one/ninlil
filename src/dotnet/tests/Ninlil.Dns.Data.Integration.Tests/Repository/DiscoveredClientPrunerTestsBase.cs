using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>Checks the final eligibility test and cleanup of dependent rows on every database.</summary>
public abstract class DiscoveredClientPrunerTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Changes since candidate selection must protect a device from a stale deletion request.</summary>
    [Fact]
    public async Task TryDeleteAsync_AfterAcknowledgementOrFreshSighting_PreservesDeviceAndLinks()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddDays(-30);
        Guid expired = Guid.NewGuid();
        Guid reviewed = Guid.NewGuid();
        Guid fresh = Guid.NewGuid();
        Guid other = Guid.NewGuid();
        Guid[] ids = [expired, reviewed, fresh, other];
        await using (AsyncServiceScope write = database.Services.CreateAsyncScope())
        {
            IServiceProvider services = write.ServiceProvider;
            foreach (Guid id in ids)
            {
                await services
                    .GetRequiredService<IDnsClientRepository>()
                    .AddAsync(
                        new DnsClientEntity
                        {
                            Id = id,
                            Origin =
                                id == other
                                    ? DnsClientOriginEnum.Manual
                                    : DnsClientOriginEnum.Discovered,
                        }
                    );
                await services
                    .GetRequiredService<IDnsClientAddressRepository>()
                    .AddAsync(Address(id, cutoff.AddDays(-1)));
                await services
                    .GetRequiredService<IDnsClientScheduleRepository>()
                    .AddAsync(
                        new DnsClientScheduleEntity
                        {
                            Id = Guid.NewGuid(),
                            ClientId = id,
                            TimeZoneId = "UTC",
                        }
                    );
                await services
                    .GetRequiredService<IDnsClientListAssignmentRepository>()
                    .AddAsync(
                        new DnsClientListAssignmentEntity
                        {
                            Id = Guid.NewGuid(),
                            ClientId = id,
                            ListId = Guid.NewGuid(),
                        }
                    );
                await services
                    .GetRequiredService<IDnsRewriteRepository>()
                    .AddAsync(
                        new DnsRewriteEntity
                        {
                            Id = Guid.NewGuid(),
                            ClientId = id,
                            Domain = $"{id:N}.example",
                            Target = "192.0.2.10",
                        }
                    );
            }
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        await using (AsyncServiceScope update = database.Services.CreateAsyncScope())
        {
            await update
                .ServiceProvider.GetRequiredService<IDnsClientAcknowledgement>()
                .AcknowledgeAsync(reviewed);
            await update
                .ServiceProvider.GetRequiredService<IDnsClientAddressRepository>()
                .AddAsync(Address(fresh, cutoff));
            await update.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }
        await using (AsyncServiceScope sweep = database.Services.CreateAsyncScope())
        {
            IDiscoveredClientPruner pruner =
                sweep.ServiceProvider.GetRequiredService<IDiscoveredClientPruner>();
            foreach (Guid id in ids)
                Assert.Equal(id == expired, await pruner.TryDeleteAsync(id, cutoff));
            Assert.False(await pruner.TryDeleteAsync(expired, cutoff));
        }
        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        IServiceProvider reader = read.ServiceProvider;
        foreach (Guid id in ids)
        {
            bool deleted = id == expired;
            Assert.Equal(
                deleted,
                await reader.GetRequiredService<IDnsClientRepository>().GetByIdAsync(id) is null
            );
            Assert.Equal(
                deleted,
                (
                    await reader
                        .GetRequiredService<IDnsClientAddressRepository>()
                        .ListByClientIdAsync(id)
                ).Count == 0
            );
            Assert.Equal(
                deleted,
                (
                    await reader
                        .GetRequiredService<IDnsClientScheduleRepository>()
                        .ListByClientIdAsync(id)
                ).Count == 0
            );
            Assert.Equal(
                deleted,
                (
                    await reader
                        .GetRequiredService<IDnsClientListAssignmentRepository>()
                        .ListByClientIdAsync(id)
                ).Count == 0
            );
            Assert.Equal(
                deleted,
                (
                    await reader
                        .GetRequiredService<IDnsRewriteRepository>()
                        .ListAsync(row => row.ClientId == id)
                ).Count == 0
            );
        }
    }

    private static DnsClientAddressEntity Address(Guid id, DateTimeOffset seen) =>
        new()
        {
            Id = Guid.NewGuid(),
            ClientId = id,
            ClientIdentifier = Guid.NewGuid().ToString("N"),
            FirstSeenUtc = seen,
            LastSeenUtc = seen,
        };
}

/// <summary>This class runs <see cref="DiscoveredClientPrunerTestsBase" /> on SQLite (no Docker).</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteDiscoveredClientPrunerTests(SqliteEngineFixture fixture)
    : DiscoveredClientPrunerTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientPrunerTestsBase" /> on PostgreSQL (Docker).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlDiscoveredClientPrunerTests(PostgreSqlEngineFixture fixture)
    : DiscoveredClientPrunerTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientPrunerTestsBase" /> on MySQL (Docker).</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlDiscoveredClientPrunerTests(MySqlEngineFixture fixture)
    : DiscoveredClientPrunerTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientPrunerTestsBase" /> on SQL Server (Docker).</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerDiscoveredClientPrunerTests(SqlServerEngineFixture fixture)
    : DiscoveredClientPrunerTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientPrunerTestsBase" /> on a MongoDB replica set (Docker).</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbDiscoveredClientPrunerTests(MongoDbEngineFixture fixture)
    : DiscoveredClientPrunerTestsBase(fixture);

/// <summary>This class runs <see cref="DiscoveredClientPrunerTestsBase" /> on a standalone MongoDB (Docker).</summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneDiscoveredClientPrunerTests(
    MongoDbStandaloneEngineFixture fixture
) : DiscoveredClientPrunerTestsBase(fixture);
