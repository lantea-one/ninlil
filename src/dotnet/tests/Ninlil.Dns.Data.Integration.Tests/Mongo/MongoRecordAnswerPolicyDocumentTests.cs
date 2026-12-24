using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.MongoDb.Configuration;
using Ninlil.Dns.Data.MongoDb.Maintenance;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Mongo;

/// <summary>Checks the MongoDB document shape for address policies without starting a server.</summary>
public sealed class MongoRecordAnswerPolicyDocumentTests
{
    /// <summary>Older documents omit policy fields and are readable without any backfill.</summary>
    [Fact]
    public void Deserialize_LegacyRecord_LoadsSafeDefaults()
    {
        MongoClassMapRegistrar.Register();

        RecordEntity record = BsonSerializer.Deserialize<RecordEntity>(new BsonDocument());

        Assert.Null(record.ClientGroupId);
        Assert.Null(record.FailoverPriority);
        Assert.False(record.HasAnswerPolicy());
    }

    /// <summary>Ordinary records omit the nullable policy fields and the guard tracks the new shape.</summary>
    [Fact]
    public void Serialize_RecordWithoutPolicy_OmitsFieldsAndRequiresSchemaStep()
    {
        MongoClassMapRegistrar.Register();

        BsonDocument document = new RecordEntity().ToBsonDocument();

        Assert.False(document.Contains(nameof(RecordEntity.ClientGroupId)));
        Assert.False(document.Contains(nameof(RecordEntity.FailoverPriority)));
        Assert.Contains("RecordAnswerPolicy", MongoSchemaSteps.Known);
    }
}
