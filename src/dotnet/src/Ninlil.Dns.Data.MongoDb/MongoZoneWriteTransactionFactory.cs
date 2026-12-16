using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb;

/// <summary>
///     Starts a MongoDB transaction that protects the zone's policy, records and ownership
///     through the final save. A standalone MongoDB cannot run this transaction.
/// </summary>
internal sealed class MongoZoneWriteTransactionFactory(
    IMongoClient client,
    NinlilDnsMongoContext context,
    MongoTransactionSupport support,
    MongoChangeTracker changeTracker
) : IZoneWriteTransactionFactory
{
    private const string WriteMarker = "_ninlilZoneWrite";

    /// <inheritdoc />
    public Task<IUnitOfWorkTransaction> BeginAsync(
        Guid zoneId,
        CancellationToken stoppingToken = default
    ) => BeginAsync(zoneId, creating: false, stoppingToken);

    /// <inheritdoc />
    public Task<IUnitOfWorkTransaction> BeginCreationAsync(
        Guid zoneId,
        CancellationToken stoppingToken = default
    ) => BeginAsync(zoneId, creating: true, stoppingToken);

    private async Task<IUnitOfWorkTransaction> BeginAsync(
        Guid zoneId,
        bool creating,
        CancellationToken stoppingToken
    )
    {
        context.EnsureWritable("Starting a DNS zone write");
        if (!await support.DetectAsync(stoppingToken))
            return null;

        IMongoCollection<BsonDocument> guard = null;
        BsonDocument key = null;
        if (creating)
        {
            // MongoDB cannot create a collection in a cross-shard write transaction.
            // Ensure the counter is majority committed before taking the snapshot.
            guard = context.Database.GetCollection<BsonDocument>("NinlilDnsZoneCreation");
            key = new BsonDocument("_id", "templates");
            if (
                !await guard.WithReadConcern(ReadConcern.Majority).Find(key).AnyAsync(stoppingToken)
            )
            {
                await guard
                    .WithWriteConcern(WriteConcern.WMajority)
                    .UpdateOneAsync(
                        key,
                        Builders<BsonDocument>.Update.SetOnInsert("version", 0L),
                        new UpdateOptions { IsUpsert = true },
                        stoppingToken
                    );
            }
        }

        IClientSessionHandle session = await client.StartSessionAsync(
            cancellationToken: stoppingToken
        );
        MongoZoneWriteTransaction transaction = new(session, context, changeTracker, zoneId);
        try
        {
            session.StartTransaction(
                new TransactionOptions(
                    readConcern: ReadConcern.Snapshot,
                    readPreference: ReadPreference.Primary,
                    writeConcern: WriteConcern.WMajority
                )
            );
            transaction.Attach();

            if (creating)
            {
                // A new zone has no row to lock and the name index is not unique. Every
                // template transaction advances one shared counter before checking names.
                // The counter holds no zone data and never reserves a DNS name.
                try
                {
                    UpdateResult update = await guard.UpdateOneAsync(
                        session,
                        key,
                        Builders<BsonDocument>.Update.Inc("version", 1L),
                        cancellationToken: stoppingToken
                    );
                    if (update.MatchedCount != 1)
                        throw new ConflictException(
                            "The zone creation guard is unavailable. Retry the request."
                        );
                }
                catch (MongoException exception)
                    when (exception.HasErrorLabel("TransientTransactionError")
                        || exception is MongoCommandException { Code: 112 }
                    )
                {
                    throw new ConflictException(
                        "Another zone template is being created. Retry the request."
                    );
                }
                return transaction;
            }

            // MongoDB's snapshot alone does not prevent two writers from changing different
            // documents after reading the same state. Make every protected writer touch the
            // zone document first. The marker exists only within the transaction.
            await context.Zones.UpdateOneAsync(
                session,
                zone => zone.Id == zoneId,
                Builders<ZoneEntity>.Update.Set(WriteMarker, Guid.NewGuid().ToString("N")),
                cancellationToken: stoppingToken
            );
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    /// <summary>Shares the session with the repositories and publishes changes after commit.</summary>
    private sealed class MongoZoneWriteTransaction(
        IClientSessionHandle session,
        NinlilDnsMongoContext context,
        MongoChangeTracker changeTracker,
        Guid zoneId
    ) : IUnitOfWorkTransaction
    {
        private bool attached;

        /// <summary>Shares the active session with the repositories in this scope.</summary>
        public void Attach()
        {
            changeTracker.AttachZoneWrite(session);
            attached = true;
        }

        /// <inheritdoc />
        public async Task CommitAsync(CancellationToken stoppingToken = default)
        {
            await context.Zones.UpdateOneAsync(
                session,
                zone => zone.Id == zoneId,
                Builders<ZoneEntity>.Update.Unset(WriteMarker),
                cancellationToken: stoppingToken
            );
            await session.CommitTransactionAsync(stoppingToken);
            Detach(committed: true);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (session.IsInTransaction)
                    await session.AbortTransactionAsync(CancellationToken.None);
            }
            finally
            {
                session.Dispose();
                Detach(committed: false);
            }
        }

        private void Detach(bool committed)
        {
            if (!attached)
                return;

            attached = false;
            changeTracker.FinishZoneWrite(committed);
        }
    }
}
