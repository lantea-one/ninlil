using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Data.MongoDb;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.QueryLog;

/// <summary>
///     Checks that searches apply the same defaults as deserialization for query-log documents
///     stored without outcome fields. The test uses a real standalone MongoDB container.
/// </summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbLegacyQueryLogTests(MongoDbStandaloneEngineFixture fixture)
{
    /// <summary>A missing outcome matches the same filters as an explicit Server response to a query.</summary>
    [Fact]
    public async Task SearchAsync_WithLegacyAndCurrentDocuments_MatchesBothDefaults()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        NinlilDnsMongoContext context =
            scope.ServiceProvider.GetRequiredService<NinlilDnsMongoContext>();

        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DnsQueryLogEntryEntity legacyEntry = new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = now,
            OccurredAtUtc = now,
            QueriedName = "legacy.example",
        };
        BsonDocument legacy = legacyEntry.ToBsonDocument();
        legacy.Remove(nameof(DnsQueryLogEntryEntity.Opcode));
        legacy.Remove(nameof(DnsQueryLogEntryEntity.AnswerSource));

        IMongoCollection<BsonDocument> rawCollection = context.Database.GetCollection<BsonDocument>(
            context.DnsQueryLogEntries.CollectionNamespace.CollectionName
        );
        await rawCollection.InsertOneAsync(legacy);

        IDnsQueryLogRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnsQueryLogRepository>();
        await repository.AddRangeAsync([
            new DnsQueryLogEntryEntity
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = now.AddSeconds(1),
                OccurredAtUtc = now.AddSeconds(1),
                QueriedName = "server.example",
            },
            new DnsQueryLogEntryEntity
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = now.AddSeconds(2),
                OccurredAtUtc = now.AddSeconds(2),
                QueriedName = "blocked.example",
                Opcode = DnsOpcodeEnum.Update,
                AnswerSource = DnsAnswerSourceEnum.Blocked,
            },
        ]);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        DnsQueryLogSearchCriteria criteria = new(
            Opcode: DnsOpcodeEnum.Query,
            AnswerSource: DnsAnswerSourceEnum.Server,
            BlockedOnly: false
        );
        IReadOnlyList<DnsQueryLogEntryEntity> rows = await repository.SearchAsync(
            criteria,
            skip: 0,
            take: 10
        );
        Assert.Equal(["server.example", "legacy.example"], rows.Select(row => row.QueriedName));
        Assert.Equal(2, await repository.CountAsync(criteria));
        Assert.All(
            rows,
            row =>
            {
                Assert.Equal(DnsOpcodeEnum.Query, row.Opcode);
                Assert.Equal(DnsAnswerSourceEnum.Server, row.AnswerSource);
            }
        );
    }
}
