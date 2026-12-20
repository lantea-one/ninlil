using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>Verifies the database aggregate used to sample DHCP lease gauges.</summary>
public abstract class ActiveLeaseCountTestsBase(EngineFixtureBase fixture)
{
    /// <summary>
    ///     Groups by scope ID and protocol and counts only active, unexpired leases.
    /// </summary>
    [Fact]
    public async Task CountActiveByScope_WithMixedStatesAndExpiries_CountsActiveLeases()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid scopeA = Guid.NewGuid();
        Guid scopeB = Guid.NewGuid();
        Guid inactiveScope = Guid.NewGuid();
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        await using (AsyncServiceScope seed = database.Services.CreateAsyncScope())
        {
            ILeaseRepository leases = seed.ServiceProvider.GetRequiredService<ILeaseRepository>();
            await leases.AddAsync(
                NewLease(
                    scopeA,
                    "scope-a",
                    "192.0.2.1",
                    InternetProtocolVersionEnum.IPv4,
                    LeaseStateEnum.Active,
                    now.AddMinutes(1)
                )
            );
            await leases.AddAsync(
                NewLease(
                    scopeA,
                    "old-name",
                    "192.0.2.2",
                    InternetProtocolVersionEnum.IPv4,
                    LeaseStateEnum.Active,
                    null
                )
            );
            await leases.AddAsync(
                NewLease(
                    scopeA,
                    "scope-a",
                    "192.0.2.3",
                    InternetProtocolVersionEnum.IPv4,
                    LeaseStateEnum.Active,
                    now
                )
            );
            await leases.AddAsync(
                NewLease(
                    scopeA,
                    "scope-a",
                    "192.0.2.4",
                    InternetProtocolVersionEnum.IPv4,
                    LeaseStateEnum.Active,
                    now.AddMinutes(-1)
                )
            );
            await leases.AddAsync(
                NewLease(
                    scopeB,
                    "scope-a",
                    "192.0.2.5",
                    InternetProtocolVersionEnum.IPv4,
                    LeaseStateEnum.Active,
                    now.AddMinutes(1)
                )
            );
            await leases.AddAsync(
                NewLease(
                    scopeB,
                    "scope-a",
                    "2001:db8::1",
                    InternetProtocolVersionEnum.IPv6,
                    LeaseStateEnum.Active,
                    now.AddMinutes(1)
                )
            );
            await leases.AddAsync(
                NewLease(
                    inactiveScope,
                    "inactive",
                    "192.0.2.6",
                    InternetProtocolVersionEnum.IPv4,
                    LeaseStateEnum.Offered,
                    now.AddMinutes(1)
                )
            );
            await leases.AddAsync(
                NewLease(
                    inactiveScope,
                    "inactive",
                    "192.0.2.7",
                    InternetProtocolVersionEnum.IPv4,
                    LeaseStateEnum.Released,
                    null
                )
            );
            await seed.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        ILeaseRepository repository = read.ServiceProvider.GetRequiredService<ILeaseRepository>();
        IReadOnlyList<ActiveLeaseCount> counts = await repository.CountActiveByScopeAsync(now);
        Assert.Equal(3, counts.Count);
        Assert.Contains(new ActiveLeaseCount(scopeA, InternetProtocolVersionEnum.IPv4, 2), counts);
        Assert.Contains(new ActiveLeaseCount(scopeB, InternetProtocolVersionEnum.IPv4, 1), counts);
        Assert.Contains(new ActiveLeaseCount(scopeB, InternetProtocolVersionEnum.IPv6, 1), counts);
    }

    private static LeaseEntity NewLease(
        Guid scopeId,
        string scopeName,
        string address,
        InternetProtocolVersionEnum protocolVersion,
        LeaseStateEnum state,
        DateTimeOffset? expiry
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            ProtocolVersion = protocolVersion,
            ScopeId = scopeId,
            ScopeName = scopeName,
            ClientIdentifier = $"client-{address}",
            IpAddress = address,
            State = state,
            LeaseExpiresAtUtc = expiry,
        };
}

/// <summary>This class runs <see cref="ActiveLeaseCountTestsBase" /> on SQLite (no Docker).</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteActiveLeaseCountTests(SqliteEngineFixture fixture)
    : ActiveLeaseCountTestsBase(fixture);

/// <summary>This class runs <see cref="ActiveLeaseCountTestsBase" /> on PostgreSQL (Docker).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlActiveLeaseCountTests(PostgreSqlEngineFixture fixture)
    : ActiveLeaseCountTestsBase(fixture);

/// <summary>This class runs <see cref="ActiveLeaseCountTestsBase" /> on MySQL (Docker).</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlActiveLeaseCountTests(MySqlEngineFixture fixture)
    : ActiveLeaseCountTestsBase(fixture);

/// <summary>This class runs <see cref="ActiveLeaseCountTestsBase" /> on SQL Server (Docker).</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerActiveLeaseCountTests(SqlServerEngineFixture fixture)
    : ActiveLeaseCountTestsBase(fixture);

/// <summary>This class runs <see cref="ActiveLeaseCountTestsBase" /> on a MongoDB replica set (Docker).</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbActiveLeaseCountTests(MongoDbEngineFixture fixture)
    : ActiveLeaseCountTestsBase(fixture);

/// <summary>This class runs <see cref="ActiveLeaseCountTestsBase" /> on a standalone MongoDB (Docker).</summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneActiveLeaseCountTests(MongoDbStandaloneEngineFixture fixture)
    : ActiveLeaseCountTestsBase(fixture);
