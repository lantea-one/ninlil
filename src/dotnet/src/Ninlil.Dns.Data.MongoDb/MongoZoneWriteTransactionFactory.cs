using MongoDB.Driver;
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
    public async Task<IUnitOfWorkTransaction> BeginAsync(
        Guid zoneId,
        CancellationToken stoppingToken = default
    )
    {
        context.EnsureWritable("Starting a DNS zone write");
        if (!await support.DetectAsync(stoppingToken))
            return null;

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
