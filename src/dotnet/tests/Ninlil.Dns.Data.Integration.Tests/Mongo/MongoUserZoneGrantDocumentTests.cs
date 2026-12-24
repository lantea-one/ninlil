using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.MongoDb.Configuration;
using Ninlil.Dns.Data.MongoDb.Maintenance;
using JsonSerializer = Ninlil.Common.Serializer.JsonSerializer;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Mongo;

/// <summary>Verifies persisted grant representations without a running MongoDB instance.</summary>
public sealed class MongoUserZoneGrantDocumentTests
{
    /// <summary>Legacy and unrestricted user documents omit the grant field.</summary>
    [Fact]
    public void Deserialize_UserWithoutGrant_DefaultsToUnrestricted()
    {
        MongoClassMapRegistrar.Register();

        UserEntity user = BsonSerializer.Deserialize<UserEntity>(new BsonDocument());
        Assert.Null(user.AllowedZoneIds);
        Assert.Equal(0, user.ZoneGrantVersion);
        Assert.False(user.ToBsonDocument().Contains(nameof(UserEntity.AllowedZoneIds)));
        Assert.Contains("UserZoneGrants", MongoSchemaSteps.Known);
    }

    /// <summary>An explicit deny-all grant is written as an empty array.</summary>
    [Fact]
    public void Serialize_DenyAllGrant_WritesAnEmptyArray()
    {
        MongoClassMapRegistrar.Register();
        UserEntity user = new();
        user.SetAllowedZoneIds([]);

        BsonDocument document = user.ToBsonDocument();
        Assert.True(document.TryGetValue(nameof(UserEntity.AllowedZoneIds), out BsonValue grants));
        Assert.Empty(grants.AsBsonArray);
        Assert.Empty(BsonSerializer.Deserialize<UserEntity>(document).AllowedZoneIds);
    }

    /// <summary>Backup JSON round-trips both empty and populated grant arrays.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Serialize_ScopedAccountBackup_PreservesGrants(bool empty)
    {
        UserEntity user = new();
        Guid[] ids = empty ? [] : [Guid.NewGuid()];
        user.SetAllowedZoneIds(ids, 15);

        string json = JsonSerializer.Serialize(user);
        UserEntity restored = JsonSerializer.Deserialize<UserEntity>(json);
        Assert.Equal(ids, restored.AllowedZoneIds);
        Assert.Equal(15, restored.ZoneGrantVersion);
        Assert.False(restored.TakeZoneGrantChange());
    }
}
