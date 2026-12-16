using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Abstractions.Routing;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb;

/// <summary>
///     This class gives MongoDB the "stage now, write later" behavior that the Entity Framework
///     Core change tracker gives the relational providers. Every MongoDB driver call writes
///     immediately, so a Mongo repository's <c>Add</c>, <c>Update</c> and <c>Remove</c> do not
///     touch the server: they hand this class a function that performs the write, and
///     <see cref="MongoUnitOfWork.SaveChangesAsync" /> later runs everything staged, in order.
///     When <see cref="MongoTransactionSupport" /> reports a replica set or sharded cluster, the
///     transactional writes run in one multi-document transaction, so a failure leaves none of
///     them behind. On a standalone server they run one by one without a transaction. A flush that
///     completes reports the entity types it wrote to <see cref="IEntityChangeNotifier" />; one
///     that throws reports nothing, even if some of its writes landed (standalone server,
///     filter-list refresh), because the caches still expire on their time-to-live. It is
///     registered as scoped, so all repositories serving one request share the same pending
///     writes.
/// </summary>
/// <param name="client">The MongoDB client used to start the transaction session.</param>
/// <param name="context">
///     The context of the scope. Staging and flushing throw when it is the read-only replica view,
///     so a scope that reads from a replica cannot write.
/// </param>
/// <param name="transactionSupport">Tells whether the deployment can run transactions.</param>
/// <param name="notifier">
///     The notifier told which entity types a flush wrote, once every write of the flush has
///     succeeded.
/// </param>
/// <param name="principal">
///     The user the scope works for. A flush that wrote tells it, so the router keeps the user's
///     next reads on the primary (read-your-own-writes). Null outside a dependency-injection
///     scope that registers it.
/// </param>
/// <param name="logger">
///     The logger that records the driver error behind a unique-index conflict. Null outside a
///     dependency-injection scope that registers it.
/// </param>
public class MongoChangeTracker(
    IMongoClient client,
    NinlilDnsMongoContext context,
    MongoTransactionSupport transactionSupport,
    IEntityChangeNotifier notifier,
    StoragePrincipal principal = null,
    ILogger<MongoChangeTracker> logger = null
)
{
    /// <summary>
    ///     This property contains every write staged so far, waiting to be flushed.
    /// </summary>
    private readonly List<PendingOperation> _pendingOperations = [];
    private readonly HashSet<Type> zoneWriteTypes = [];

    /// <summary>The current zone transaction's session, shared by its repository reads and writes.</summary>
    internal IClientSessionHandle ZoneWriteSession { get; private set; }

    /// <summary>Attaches the session before the zone's data is read in this scope.</summary>
    internal void AttachZoneWrite(IClientSessionHandle session)
    {
        if (ZoneWriteSession is not null || _pendingOperations.Count != 0)
            throw new InvalidOperationException("A zone transaction needs a fresh storage scope.");

        ZoneWriteSession = session;
    }

    /// <summary>Releases the session and any deferred notifications for this zone write.</summary>
    internal void FinishZoneWrite(bool committed)
    {
        ZoneWriteSession = null;
        _pendingOperations.Clear();
        Type[] changedTypes = [.. zoneWriteTypes];
        zoneWriteTypes.Clear();
        if (committed && changedTypes.Length != 0)
            NotifyChanged(changedTypes);
    }

    /// <summary>
    ///     This type pairs a staged write with whether it belongs inside the transaction.
    /// </summary>
    /// <param name="Operation">The write to perform.</param>
    /// <param name="Transactional">Whether the write runs inside the transaction.</param>
    /// <param name="EntityType">The entity type the write changes, for the change signal.</param>
    private readonly record struct PendingOperation(
        Type EntityType,
        Func<IClientSessionHandle, CancellationToken, Task> Operation,
        bool Transactional
    );

    /// <summary>
    ///     This method tells whether the server rejected a write for a duplicate key (error code
    ///     11000), however the driver reports it: a single write, a bulk write or a command error.
    /// </summary>
    private static bool IsDuplicateKey(Exception exception) =>
        exception switch
        {
            MongoWriteException write => write.WriteError.Category
                == ServerErrorCategory.DuplicateKey,
            MongoBulkWriteException bulk => bulk.WriteErrors.Any(error =>
                error.Category == ServerErrorCategory.DuplicateKey
            ),
            MongoCommandException command => command.Code == 11000,
            _ => false,
        };

    /// <summary>
    ///     This method stages a single write to be performed the next time
    ///     <see cref="FlushAsync" /> runs.
    /// </summary>
    /// <param name="entityType">
    ///     The type of the entity the write adds, changes or removes. It is reported to
    ///     <see cref="IEntityChangeNotifier" /> after the flush succeeds.
    /// </param>
    /// <param name="operation">
    ///     The write to perform, given the session of the running transaction (<see langword="null" />
    ///     when no transaction is used; see <see cref="MongoSessionWrites" />) and the cancellation
    ///     token to observe. The driver can run it more than once when it retries a transient
    ///     transaction error, so it must be safe to repeat after an aborted attempt.
    /// </param>
    /// <param name="transactional">
    ///     <see langword="true" /> to run the write inside the transaction. <see langword="false" />
    ///     runs it after the transaction has committed, for writes too large for MongoDB's
    ///     transaction limits (a transaction lives 60 seconds by default).
    /// </param>
    public void Stage(
        Type entityType,
        Func<IClientSessionHandle, CancellationToken, Task> operation,
        bool transactional = true
    )
    {
        context.EnsureWritable("Staging a MongoDB write");

        _pendingOperations.Add(new PendingOperation(entityType, operation, transactional));
    }

    /// <summary>
    ///     This method performs every write staged so far, in the order it was staged, and then
    ///     forgets them. Transactional writes run first, together in one transaction when the
    ///     deployment supports it; the non-transactional writes follow in order.
    /// </summary>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>The number of writes that were performed.</returns>
    /// <exception cref="Abstractions.Routing.StorageReadOnlyException">
    ///     The scope reads from a replica.
    /// </exception>
    /// <exception cref="ConflictException">
    ///     A write violated a unique index (for example a second DHCP custom option with the same
    ///     tag on one scope). The API maps it to 409.
    /// </exception>
    public async Task<int> FlushAsync(CancellationToken stoppingToken = default)
    {
        context.EnsureWritable("SaveChanges");

        // Snapshot and clear the list first, so a write staged while flushing is not run twice.
        PendingOperation[] operations = [.. _pendingOperations];
        _pendingOperations.Clear();

        if (operations.Length == 0)
            return 0;

        try
        {
            if (ZoneWriteSession is { } zoneSession)
            {
                // The zone authorization and its writes must share one snapshot. A driver retry
                // of staged writes alone would replay a decision based on an obsolete snapshot.
                if (operations.Any(item => !item.Transactional))
                    throw new InvalidOperationException(
                        "A zone transaction requires transactional writes."
                    );

                foreach (PendingOperation item in operations)
                {
                    await item.Operation(zoneSession, stoppingToken);
                    zoneWriteTypes.Add(item.EntityType);
                }

                return operations.Length;
            }

            PendingOperation[] transactional = operations
                .Where(item => item.Transactional)
                .ToArray();
            PendingOperation[] afterCommit = operations
                .Where(item => !item.Transactional)
                .ToArray();

            if (transactional.Length > 0)
            {
                if (await transactionSupport.DetectAsync(stoppingToken))
                {
                    using IClientSessionHandle session = await client.StartSessionAsync(
                        cancellationToken: stoppingToken
                    );

                    await session.WithTransactionAsync(
                        async (transactionSession, token) =>
                        {
                            foreach (PendingOperation item in transactional)
                                await item.Operation(transactionSession, token);

                            return true;
                        },
                        cancellationToken: stoppingToken
                    );
                }
                else
                {
                    foreach (PendingOperation item in transactional)
                        await item.Operation(null, stoppingToken);
                }
            }

            foreach (PendingOperation item in afterCommit)
                await item.Operation(null, stoppingToken);
        }
        catch (Exception exception) when (IsDuplicateKey(exception))
        {
            // A unique index rejected a write (code 11000). The relational engines have the same
            // constraints; the controllers answer 409 for a duplicate they see first, and this
            // is the same answer for the concurrent write that slipped past their check.
            // The 409 text stays generic; the driver error names the collection and index.
            logger?.LogWarning(
                exception,
                "A write was rejected by a unique index: {Detail}",
                (exception as MongoWriteException)?.WriteError.Message ?? exception.Message
            );
            throw new ConflictException(
                "A value that must be unique is already in use by another entry."
            );
        }

        // Every write has succeeded (an exception above skips this line), so tell the caches.
        NotifyChanged([.. operations.Select(item => item.EntityType).Distinct()]);
        return operations.Length;
    }

    private void NotifyChanged(IReadOnlyCollection<Type> changedTypes)
    {
        notifier.NotifyChanged(changedTypes);
        principal?.ReportWrite();
    }
}
