using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Data.MongoDb;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Mongo;

/// <summary>
///     Reads a scope without allocation policy fields from a MongoDB container.
///     Writing BSON directly keeps the serializer from filling in the defaults on insert.
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDhcpScopeSettingsTests(MongoDbEngineFixture fixture)
{
    /// <summary>Missing policy fields leave the pool open to unknown clients with no exclusions.</summary>
    [Fact]
    public async Task GetByIdAsync_WithNoAllocationPolicyFields_ReturnsUnrestrictedDefaults()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context =
            database.Services.GetRequiredService<NinlilDnsMongoContext>();
        Guid scopeId = Guid.NewGuid();
        BsonDocument document = new()
        {
            { "_id", new BsonBinaryData(scopeId, GuidRepresentation.Standard) },
            { "Name", "lan" },
            { "RangeStartAddress", "192.0.2.10" },
            { "RangeEndAddress", "192.0.2.200" },
            { "SubnetPrefixLength", 24 },
        };
        await context
            .Database.GetCollection<BsonDocument>("NinlilDhcpScopes")
            .InsertOneAsync(document);

        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        DhcpScopeEntity scope = await read
            .ServiceProvider.GetRequiredService<IDhcpScopeRepository>()
            .GetByIdAsync(scopeId);
        Assert.Equal("lan", scope.Name);
        Assert.Empty(scope.ExcludedRanges);
        Assert.False(scope.KnownClientsOnly);
        Assert.Equal(DhcpHostNameConflictPolicyEnum.Refuse, scope.HostNameConflictPolicy);
    }
}
