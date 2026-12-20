using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Data.MongoDb;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Mongo;

/// <summary>Simulates a stopped retention worker on a MongoDB server without transactions.</summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class DiscoveredClientCleanupTests(MongoDbStandaloneEngineFixture fixture)
{
    /// <summary>Recovery releases an orphan identifier but preserves a client that won the deletion race.</summary>
    [Fact]
    public async Task RecoverAsync_AfterInterruptedDeletion_RemovesOnlyOrphanedLinks()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        NinlilDnsMongoContext context =
            scope.ServiceProvider.GetRequiredService<NinlilDnsMongoContext>();
        IMongoCollection<BsonDocument> pending = context.Database.GetCollection<BsonDocument>(
            "NinlilDnsPendingClientCleanup"
        );
        Guid removed = Guid.NewGuid();
        Guid kept = Guid.NewGuid();
        await context.DnsClients.InsertOneAsync(
            new DnsClientEntity
            {
                Id = kept,
                Origin = DnsClientOriginEnum.Discovered,
                IsAcknowledged = true,
            }
        );
        foreach (Guid id in new[] { removed, kept })
        {
            await context.DnsClientAddresses.InsertOneAsync(
                new DnsClientAddressEntity
                {
                    Id = Guid.NewGuid(),
                    ClientId = id,
                    ClientIdentifier = id.ToString("N"),
                }
            );
            await pending.InsertOneAsync(
                new BsonDocument
                {
                    { "_id", ObjectId.GenerateNewId(DateTime.UtcNow.AddHours(-1)) },
                    { "ClientId", id.ToString() },
                }
            );
        }

        IDiscoveredClientPruner pruner =
            scope.ServiceProvider.GetRequiredService<IDiscoveredClientPruner>();
        Assert.True(await pruner.RecoverAsync());
        Assert.False(await pruner.RecoverAsync());
        Assert.Equal(
            kept,
            Assert.Single(await context.DnsClientAddresses.Find(_ => true).ToListAsync()).ClientId
        );
        Assert.Empty(await pending.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync());
    }
}
