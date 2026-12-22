using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Data.MongoDb;
using Ninlil.Dns.Data.MongoDb.Maintenance;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Mongo;

/// <summary>
///     This class tests <see cref="MongoStartupGuard" /> against a real MongoDB container (the
///     replica-set fixture): a fresh database records every known schema step, a step this build
///     does not know refuses the start before any backfill runs, a failing backfill is reported
///     as a retryable refusal, and a second start adds no duplicate step documents. It needs
///     Docker, so it carries the <c>RequiresDocker</c> category.
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoStartupGuardTests(MongoDbEngineFixture fixture)
{
    private static NinlilDnsMongoContext GetContext(EngineDatabase database) =>
        database.Services.GetRequiredService<NinlilDnsMongoContext>();

    private static Task InsertLegacyClientAsync(NinlilDnsMongoContext context) =>
        context
            .Database.GetCollection<BsonDocument>("NinlilDnsClients")
            .InsertOneAsync(
                new BsonDocument
                {
                    { "_id", new BsonBinaryData(Guid.NewGuid(), GuidRepresentation.Standard) },
                    { "ClientIdentifier", "legacy-device" },
                    { "ProtocolVersion", BsonNull.Value },
                }
            );

    private static Task<long> CountLegacyClientsAsync(NinlilDnsMongoContext context) =>
        context
            .Database.GetCollection<BsonDocument>("NinlilDnsClients")
            .CountDocumentsAsync(Builders<BsonDocument>.Filter.Exists("ClientIdentifier"));

    /// <summary>
    ///     An empty database gets a marker with the application version and timestamp for every
    ///     known step.
    /// </summary>
    [Fact]
    public async Task RunAsync_OnAFreshDatabase_RecordsEveryKnownStep()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context = GetContext(database);

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        List<BsonDocument> steps = await context.SchemaSteps.Find(_ => true).ToListAsync();
        Assert.Equal(
            MongoSchemaSteps.Known.Order(),
            steps.Select(step => step["_id"].AsString).Order()
        );
        Assert.All(steps, step => Assert.True(step.Contains("appliedAtUtc")));
        Assert.All(
            steps,
            step => Assert.False(string.IsNullOrEmpty(step["applicationVersion"].AsString))
        );
    }

    /// <summary>The client schema step acknowledges legacy rows and is safe to repeat.</summary>
    [Fact]
    public async Task RunAsync_WithLegacyAndDiscoveredClients_AcknowledgesOnlyLegacyRows()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context = GetContext(database);
        Guid legacyId = Guid.NewGuid();
        Guid discoveredId = Guid.NewGuid();
        await context.DnsClients.InsertManyAsync([
            new() { Id = legacyId },
            new() { Id = discoveredId, Origin = DnsClientOriginEnum.Discovered },
        ]);
        await context.DnsClients.UpdateOneAsync(
            client => client.Id == legacyId,
            Builders<DnsClientEntity>.Update.Unset(client => client.IsAcknowledged)
        );

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);
        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        Assert.True(
            (
                await context.DnsClients.Find(client => client.Id == legacyId).SingleAsync()
            ).IsAcknowledged
        );
        Assert.False(
            (
                await context.DnsClients.Find(client => client.Id == discoveredId).SingleAsync()
            ).IsAcknowledged
        );
        Assert.Equal(
            1,
            await context.SchemaSteps.CountDocumentsAsync(
                Builders<BsonDocument>.Filter.Eq("_id", nameof(MongoSchemaSteps.DiscoveredClients))
            )
        );
    }

    /// <summary>Rollup uniqueness leaves duplicate legacy measurements readable after startup.</summary>
    [Fact]
    public async Task RunAsync_WithDuplicateLegacyMetrics_KeepsBothSamples()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        NinlilDnsMongoContext context = GetContext(database);
        DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await context.Metrics.InsertManyAsync(
            Enumerable
                .Range(1, 2)
                .Select(value => new MetricEntity
                {
                    Id = Guid.NewGuid(),
                    Category = "dns",
                    Name = "queries.total",
                    CreatedAtUtc = start,
                    TimestampUtc = start,
                    Value = value,
                })
        );
        await context.Metrics.UpdateManyAsync(
            _ => true,
            Builders<MetricEntity>.Update.Unset(row => row.NodeId).Unset(row => row.BucketSeconds)
        );

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IMetricRepository metrics = scope.ServiceProvider.GetRequiredService<IMetricRepository>();
        IReadOnlyList<MetricEntity> samples = await metrics.QueryAsync(
            "dns",
            "queries.total",
            start,
            start
        );
        Assert.Equal(new double[] { 1, 2 }, samples.Select(sample => sample.Value).Order());
        Assert.Empty(await metrics.ListNodeIdsAsync(start, start.AddHours(1)));
        MetricIncrement increment = new(Guid.NewGuid(), "dns", "queries.total", 60, start, 5);
        await Task.WhenAll(metrics.AddAsync([increment]), metrics.AddAsync([increment]));
        Assert.Equal(
            10,
            Assert
                .Single(
                    await metrics.SumByNameAsync("dns", null, 60, start, start.AddHours(1), null)
                )
                .Value
        );
    }

    /// <summary>
    ///     A database that already holds the <c>ZoneJournalSoaHistory</c> step (a start of this
    ///     version) starts again: the step is known, and it has no backfill to run.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithTheZoneJournalSoaHistoryStepStored_StartsAndKeepsTheStep()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context = GetContext(database);
        await context.SchemaSteps.InsertOneAsync(
            new BsonDocument("_id", MongoSchemaSteps.ZoneJournalSoaHistory)
        );

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        Assert.Equal(
            1,
            await context.SchemaSteps.CountDocumentsAsync(
                Builders<BsonDocument>.Filter.Eq("_id", MongoSchemaSteps.ZoneJournalSoaHistory)
            )
        );
    }

    /// <summary>
    ///     An unknown marker makes startup refuse before transforming either schema metadata or
    ///     legacy clients.
    /// </summary>
    [Fact]
    public async Task RunAsync_WithAnUnknownStoredStep_RefusesAndRunsNoBackfill()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context = GetContext(database);
        await context.SchemaSteps.InsertOneAsync(new BsonDocument("_id", "FromTheFuture"));
        await InsertLegacyClientAsync(context);

        DatabaseStartupRefusedException refusal =
            await Assert.ThrowsAsync<DatabaseStartupRefusedException>(() =>
                MongoStartupGuard.RunAsync(context, NullLogger.Instance)
            );

        Assert.Contains("FromTheFuture", refusal.Message);
        Assert.Equal(1, await CountLegacyClientsAsync(context));
        Assert.Equal(1, await context.SchemaSteps.CountDocumentsAsync(_ => true));
    }

    /// <summary>
    ///     A failed client address backfill names the step and preserves its cause without
    ///     recording it as applied.
    /// </summary>
    [Fact]
    public async Task RunAsync_WhenABackfillFails_RefusesAndSaysItIsSafeToRetry()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context = GetContext(database);

        // A validator that rejects every document makes the backfill's address upsert fail.
        await context.Database.CreateCollectionAsync(
            "NinlilDnsClientAddresses",
            new CreateCollectionOptions<BsonDocument>
            {
                Validator = new BsonDocumentFilterDefinition<BsonDocument>(
                    new BsonDocument("neverPresentField", new BsonDocument("$exists", true))
                ),
                ValidationAction = DocumentValidationAction.Error,
                ValidationLevel = DocumentValidationLevel.Strict,
            }
        );
        await InsertLegacyClientAsync(context);

        DatabaseStartupRefusedException refusal =
            await Assert.ThrowsAsync<DatabaseStartupRefusedException>(() =>
                MongoStartupGuard.RunAsync(context, NullLogger.Instance)
            );

        Assert.Contains(MongoSchemaSteps.DnsClientAddressLegacyBackfill, refusal.Message);
        Assert.Contains("safe to retry", refusal.Message);
        Assert.NotNull(refusal.InnerException);
        Assert.Equal(0, await context.SchemaSteps.CountDocumentsAsync(_ => true));
    }

    /// <summary>
    ///     A second startup keeps one marker per step after converting the legacy client data.
    /// </summary>
    [Fact]
    public async Task RunAsync_RunTwice_KeepsOneDocumentPerStepAndConvertsLegacyData()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context = GetContext(database);
        await InsertLegacyClientAsync(context);

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);
        List<BsonDocument> first = await context.SchemaSteps.Find(_ => true).ToListAsync();
        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);
        List<BsonDocument> second = await context.SchemaSteps.Find(_ => true).ToListAsync();

        Assert.Equal(MongoSchemaSteps.Known.Count, second.Count);
        Assert.Equal(0, await CountLegacyClientsAsync(context));
        Assert.Equal(
            first.OrderBy(step => step["_id"].AsString).Select(step => step["appliedAtUtc"]),
            second.OrderBy(step => step["_id"].AsString).Select(step => step["appliedAtUtc"])
        );
    }

    private static BsonBinaryData Guid4(Guid id) => new(id, GuidRepresentation.Standard);

    /// <summary>
    ///     The <c>DhcpLeaseScopeIdBackfill</c> step gives each legacy lease document (no
    ///     <c>ScopeId</c> field) the <c>_id</c> of the scope whose name it holds, deletes a legacy
    ///     lease whose name matches no scope, leaves a document that already has a scope id
    ///     alone, and changes nothing on a second start.
    /// </summary>
    [Fact]
    public async Task RunAsync_BackfillsTheScopeIdOfLegacyLeasesAndDeletesOrphans()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        NinlilDnsMongoContext context = GetContext(database);
        IMongoCollection<BsonDocument> scopes = context.Database.GetCollection<BsonDocument>(
            "NinlilDhcpScopes"
        );
        IMongoCollection<BsonDocument> leases = context.Database.GetCollection<BsonDocument>(
            "NinlilDhcpLeases"
        );

        Guid lan = Guid.NewGuid();
        Guid guest = Guid.NewGuid();
        Guid alreadyMigrated = Guid.NewGuid();
        await scopes.InsertManyAsync([
            new BsonDocument { { "_id", Guid4(lan) }, { "Name", "lan" } },
            new BsonDocument { { "_id", Guid4(guest) }, { "Name", "guest" } },
        ]);
        await leases.InsertManyAsync([
            LegacyLease("lan", "client-1"),
            LegacyLease("lan", "client-2"),
            LegacyLease("guest", "client-1"),
            LegacyLease("deleted-scope", "client-1"),
            // A document written by this version keeps the id it has, even though its name
            // copy matches the lan scope.
            LegacyLease("lan", "client-3").Add("ScopeId", Guid4(alreadyMigrated)),
        ]);

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        Assert.Equal(2, await CountByScopeIdAsync(leases, lan));
        Assert.Equal(1, await CountByScopeIdAsync(leases, guest));
        Assert.Equal(1, await CountByScopeIdAsync(leases, alreadyMigrated));
        Assert.Equal(4, await leases.CountDocumentsAsync(_ => true));
        Assert.Equal(
            0,
            await leases.CountDocumentsAsync(Builders<BsonDocument>.Filter.Exists("ScopeId", false))
        );
        Assert.Equal(
            0,
            await leases.CountDocumentsAsync(new BsonDocument("ScopeName", "deleted-scope"))
        );

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        Assert.Equal(4, await leases.CountDocumentsAsync(_ => true));
        Assert.Equal(2, await CountByScopeIdAsync(leases, lan));
    }

    private static BsonDocument LegacyLease(string scopeName, string clientIdentifier) =>
        new()
        {
            { "_id", Guid4(Guid.NewGuid()) },
            { "ScopeName", scopeName },
            { "ClientIdentifier", clientIdentifier },
            { "IpAddress", "10.0.0.1" },
        };

    private static Task<long> CountByScopeIdAsync(
        IMongoCollection<BsonDocument> leases,
        Guid scopeId
    ) => leases.CountDocumentsAsync(new BsonDocument("ScopeId", Guid4(scopeId)));
}
