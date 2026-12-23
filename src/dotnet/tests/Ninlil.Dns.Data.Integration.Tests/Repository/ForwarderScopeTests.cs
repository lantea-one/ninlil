using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Data.MongoDb;
using Ninlil.Dns.Data.MongoDb.Maintenance;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>Exercises scoped forwarder persistence and ordering on an empty database per test.</summary>
public abstract class ForwarderScopeTestsBase(EngineFixtureBase fixture)
{
    private static DnsForwarderEntity Forwarder(
        string name,
        int order,
        Guid? client = null,
        Guid? group = null
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = DateTimeOffset.UtcNow,
            Name = name,
            DefinitionString = "192.0.2.1",
            SortOrder = order,
            ClientId = client,
            ClientGroupId = group,
        };

    /// <summary>
    ///     Even absent owners retain their identifiers. The resolver needs every enabled row,
    ///     including rows with the same endpoint but different scopes.
    /// </summary>
    [Fact]
    public async Task ListEnabledOrderedAsync_MixedScopes_PreservesScopesAndPreferenceOrder()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid client = Guid.NewGuid();
        Guid group = Guid.NewGuid();
        DnsForwarderEntity disabled = Forwarder("disabled", 0, client);
        disabled.IsDisabled = true;
        await using (AsyncServiceScope write = database.Services.CreateAsyncScope())
        {
            await write
                .ServiceProvider.GetRequiredService<IDnsForwarderRepository>()
                .AddRangeAsync([
                    disabled,
                    Forwarder("group", 3, group: group),
                    Forwarder("client", 3, client),
                    Forwarder("global", 1),
                ]);
            await write.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        IDnsForwarderRepository repository =
            read.ServiceProvider.GetRequiredService<IDnsForwarderRepository>();
        IReadOnlyList<DnsForwarderEntity> rows = await repository.ListEnabledOrderedAsync();
        Assert.Equal(["global", "client", "group"], rows.Select(row => row.Name));
        Assert.Null(rows[0].ClientId);
        Assert.Null(rows[0].ClientGroupId);
        Assert.Equal(client, rows[1].ClientId);
        Assert.Null(rows[1].ClientGroupId);
        Assert.Null(rows[2].ClientId);
        Assert.Equal(group, rows[2].ClientGroupId);
        Assert.Equal(4, await repository.CountAsync());
        Assert.Equal(disabled.Id, Assert.Single(await repository.SearchAsync(0, 1)).Id);
    }

    /// <summary>Ambiguous ownership is rejected before a row can enter the snapshot.</summary>
    [Fact]
    public async Task AddAsync_BothScopesSet_RejectsAmbiguousForwarder()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope write = database.Services.CreateAsyncScope();
        IDnsForwarderRepository repository =
            write.ServiceProvider.GetRequiredService<IDnsForwarderRepository>();
        DnsForwarderEntity ambiguous = Forwarder("dual", 2, Guid.NewGuid(), Guid.NewGuid());
        if (fixture is MongoDbEngineFixture)
            await Assert.ThrowsAsync<ArgumentException>(() => repository.AddAsync(ambiguous));
        else
        {
            await repository.AddAsync(ambiguous);
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                write.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync()
            );
        }
        Assert.Empty(await repository.ListEnabledOrderedAsync());
    }
}

/// <summary>Exercises scoped forwarders on SQLite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteForwarderScopeTests(SqliteEngineFixture fixture)
    : ForwarderScopeTestsBase(fixture);

/// <summary>Exercises scoped forwarders on PostgreSQL.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlForwarderScopeTests(PostgreSqlEngineFixture fixture)
    : ForwarderScopeTestsBase(fixture);

/// <summary>Exercises scoped forwarders on MySQL.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlForwarderScopeTests(MySqlEngineFixture fixture)
    : ForwarderScopeTestsBase(fixture);

/// <summary>Exercises scoped forwarders on SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerForwarderScopeTests(SqlServerEngineFixture fixture)
    : ForwarderScopeTestsBase(fixture);

/// <summary>Exercises scoped forwarders and compatibility with legacy documents on MongoDB.</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbForwarderScopeTests(MongoDbEngineFixture fixture)
    : ForwarderScopeTestsBase(fixture)
{
    /// <summary>Missing fields read as global without rewriting the document.</summary>
    [Fact]
    public async Task GetByIdAsync_LegacyDocument_RemainsGlobal()
    {
        Assert.Contains(MongoSchemaSteps.ForwarderScope, MongoSchemaSteps.Known);
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context =
            database.Services.GetRequiredService<NinlilDnsMongoContext>();
        Guid id = Guid.NewGuid();
        await context
            .Database.GetCollection<BsonDocument>("NinlilDnsForwarders")
            .InsertOneAsync(
                new BsonDocument
                {
                    { "_id", new BsonBinaryData(id, GuidRepresentation.Standard) },
                    { "Name", "LAN" },
                    { "DefinitionString", "192.0.2.1" },
                }
            );
        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        DnsForwarderEntity forwarder = await read
            .ServiceProvider.GetRequiredService<IDnsForwarderRepository>()
            .GetByIdAsync(id);
        Assert.Equal("LAN", forwarder.Name);
        Assert.Null(forwarder.ClientId);
        Assert.Null(forwarder.ClientGroupId);
    }
}
