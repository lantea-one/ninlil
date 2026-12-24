using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Data.MongoDb;
using Ninlil.Dns.Data.MongoDb.Maintenance;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>Checks the apex target across repository scopes on a fresh database.</summary>
public abstract class ZoneAnameTargetTestsBase(EngineFixtureBase fixture)
{
    /// <summary>Apex alias targets survive saving and can be cleared.</summary>
    [Fact]
    public async Task SaveChangesAsync_ZoneAnameTarget_RoundTripsAndClears()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid id = Guid.NewGuid();
        const string target = "edge.cdn.example.";
        await using (AsyncServiceScope write = database.Services.CreateAsyncScope())
        {
            await write
                .ServiceProvider.GetRequiredService<IZoneRepository>()
                .AddAsync(
                    new ZoneEntity
                    {
                        Id = id,
                        CreatedAtUtc = DateTimeOffset.UtcNow,
                        Name = "alias.example",
                        Type = ZoneTypeEnum.Primary,
                        AnameTarget = target,
                    }
                );
            await write.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using (AsyncServiceScope change = database.Services.CreateAsyncScope())
        {
            IZoneRepository zones = change.ServiceProvider.GetRequiredService<IZoneRepository>();
            ZoneEntity zone = await zones.GetByIdAsync(id);
            Assert.NotNull(zone);
            Assert.Equal(target, zone.AnameTarget);
            zone.AnameTarget = null;
            zones.Update(zone);
            await change.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        ZoneEntity saved = await read
            .ServiceProvider.GetRequiredService<IZoneRepository>()
            .FindByNameAsync("alias.example");
        Assert.NotNull(saved);
        Assert.Null(saved.AnameTarget);
    }
}

/// <summary>Exercises apex alias persistence on SQLite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteZoneAnameTargetTests(SqliteEngineFixture fixture)
    : ZoneAnameTargetTestsBase(fixture);

/// <summary>Exercises apex alias persistence on PostgreSQL.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlZoneAnameTargetTests(PostgreSqlEngineFixture fixture)
    : ZoneAnameTargetTestsBase(fixture);

/// <summary>Exercises apex alias persistence on MySQL.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlZoneAnameTargetTests(MySqlEngineFixture fixture)
    : ZoneAnameTargetTestsBase(fixture);

/// <summary>Exercises apex alias persistence on SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerZoneAnameTargetTests(SqlServerEngineFixture fixture)
    : ZoneAnameTargetTestsBase(fixture);

/// <summary>Exercises apex alias persistence and older zone documents on MongoDB.</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbZoneAnameTargetTests(MongoDbEngineFixture fixture)
    : ZoneAnameTargetTestsBase(fixture)
{
    /// <summary>A document without an apex alias field requires no backfill.</summary>
    [Fact]
    public async Task GetByIdAsync_LegacyDocument_AnameTargetIsNull()
    {
        Assert.Contains(MongoSchemaSteps.ZoneAnameTarget, MongoSchemaSteps.Known);
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context =
            database.Services.GetRequiredService<NinlilDnsMongoContext>();
        Guid id = Guid.NewGuid();
        await context
            .Database.GetCollection<BsonDocument>("NinlilDnsZones")
            .InsertOneAsync(
                new BsonDocument
                {
                    { "_id", new BsonBinaryData(id, GuidRepresentation.Standard) },
                    { "Name", "existing.example" },
                }
            );

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        ZoneEntity zone = await read
            .ServiceProvider.GetRequiredService<IZoneRepository>()
            .GetByIdAsync(id);
        Assert.NotNull(zone);
        Assert.Equal("existing.example", zone.Name);
        Assert.Null(zone.AnameTarget);
    }
}
