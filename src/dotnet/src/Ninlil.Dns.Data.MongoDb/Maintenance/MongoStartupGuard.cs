using System.Reflection;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Exceptions;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Maintenance;

/// <summary>
///     This class is the MongoDB counterpart of the relational startup migrator. <c>Program</c>
///     calls it once at startup, before anything else reads the database. It refuses to start
///     when the database records a schema step this build does not know (a newer version has
///     upgraded it), then runs each known backfill and records the step in the
///     <c>NinlilDnsSchemaSteps</c> collection (see <see cref="MongoSchemaSteps" />), and finally
///     creates the indexes (see <see cref="MongoIndexCatalog" />). The backfills
///     are idempotent and run on every start, so a database restored from an older backup is
///     repaired again. MongoDB has no migration snapshot: the backfills can be retried safely.
/// </summary>
public static class MongoStartupGuard
{
    /// <summary>
    ///     This method checks the recorded steps, runs the backfills, records the steps and
    ///     ensures the indexes.
    /// </summary>
    /// <param name="context">The MongoDB context of the configured database.</param>
    /// <param name="logger">The logger for the backfill results.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <exception cref="DatabaseStartupRefusedException">
    ///     A recorded step is unknown to this build, a backfill failed, or the data blocks a
    ///     step (see <see cref="DhcpCustomOptionUniqueIndexes" />).
    /// </exception>
    /// <exception cref="DatabaseStartupUnavailableException">
    ///     No primary answers the initial schema-step read.
    /// </exception>
    /// <exception cref="Abstractions.Routing.StorageReadOnlyException">
    ///     <paramref name="context" /> is the read-only replica view.
    /// </exception>
    public static async Task RunAsync(
        NinlilDnsMongoContext context,
        ILogger logger,
        CancellationToken stoppingToken = default
    )
    {
        // The guard backfills and creates indexes: primary only.
        context.EnsureWritable("The MongoDB startup guard");

        List<BsonDocument> storedSteps;
        try
        {
            storedSteps = await context
                .SchemaSteps.Find(FilterDefinition<BsonDocument>.Empty)
                .ToListAsync(stoppingToken);
        }
        catch (Exception exception)
            when (exception
                    is MongoConnectionException { IsNetworkException: true }
                        or TimeoutException
            )
        {
            // The driver reports server selection timeout on the first read, before backfills.
            throw new DatabaseStartupUnavailableException(StorageEngineEnum.MongoDb);
        }

        List<string> stored = storedSteps.Select(d => d["_id"].ToString()).ToList();

        List<string> unknown = stored
            .Where(step => !MongoSchemaSteps.Known.Contains(step))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (unknown.Count > 0)
            throw new DatabaseStartupRefusedException(
                "The database was upgraded by a newer Ninlil version (schema steps it recorded "
                    + $"that this version does not know: {string.Join(", ", unknown)}). Start "
                    + "that newer version, or restore a backup taken before the upgrade. This "
                    + "version will not start on it."
            );

        foreach (string step in MongoSchemaSteps.Known)
        {
            try
            {
                if (step == MongoSchemaSteps.SecureDynamicUpdate)
                    await MongoIndexCatalog.EnsureDnsNameOwnerIndexesAsync(context, stoppingToken);
                if (step == MongoSchemaSteps.StatisticsRollups)
                    await MongoIndexCatalog.EnsureStatisticsRollupIndexesAsync(
                        context,
                        stoppingToken
                    );

                int changed = step switch
                {
                    MongoSchemaSteps.DnsClientAddressLegacyBackfill =>
                        await DnsClientAddressLegacyBackfill.RunAsync(context, stoppingToken),
                    MongoSchemaSteps.ClusterKeyLinkLegacyBackfill =>
                        await ClusterKeyLinkLegacyBackfill.RunAsync(context, stoppingToken),
                    MongoSchemaSteps.DhcpLeaseScopeIdBackfill =>
                        await DhcpLeaseScopeIdBackfill.RunAsync(context, stoppingToken),
                    MongoSchemaSteps.DhcpCustomOptionUniqueIndexes =>
                        await DhcpCustomOptionUniqueIndexes.RunAsync(context, stoppingToken),
                    MongoSchemaSteps.DiscoveredClients =>
                        await DnsClientAcknowledgementBackfill.RunAsync(context, stoppingToken),
                    MongoSchemaSteps.NotificationChannelsReplaceWebhookSubscriptions =>
                        await UpgradeNotificationsAsync(context, stoppingToken),
                    MongoSchemaSteps.LogTimestampUtcTicks =>
                        await MongoLogTimestampBackfill.RunAsync(context, stoppingToken),
                    _ => 0,
                };

                if (changed > 0)
                    logger.LogInformation(
                        "Schema step {Step} changed {Count} documents.",
                        step,
                        changed
                    );
            }
            catch (Exception exception)
                when (exception
                        is not OperationCanceledException
                            and not DatabaseStartupRefusedException
                )
            {
                // A refusal a step throws itself (existing duplicates) already tells the
                // operator what to do, so it passes through unwrapped.
                throw new DatabaseStartupRefusedException(
                    $"The MongoDB schema step {step} failed: {exception.Message} It is safe to "
                        + "retry: fix the cause and start again.",
                    exception
                );
            }

            // Upsert, so the first application stamps the time and version and later starts
            // leave the single document alone.
            await context.SchemaSteps.UpdateOneAsync(
                Builders<BsonDocument>.Filter.Eq("_id", step),
                Builders<BsonDocument>
                    .Update.SetOnInsert("appliedAtUtc", DateTime.UtcNow)
                    .SetOnInsert("applicationVersion", ApplicationVersion),
                new UpdateOptions { IsUpsert = true },
                stoppingToken
            );
        }

        // Indexes last: the backfills above may rewrite documents, and the indexes are the
        // slowest step on a large existing database.
        await MongoIndexCatalog.EnsureAsync(context, logger, stoppingToken);
    }

    private static async Task<int> UpgradeNotificationsAsync(
        NinlilDnsMongoContext context,
        CancellationToken stoppingToken
    )
    {
        const string step = MongoSchemaSteps.NotificationChannelsReplaceWebhookSubscriptions;
        FilterDefinition<BsonDocument> markerFilter = Builders<BsonDocument>.Filter.Eq("_id", step);
        BsonDocument marker = await context
            .SchemaSteps.Find(markerFilter)
            .FirstOrDefaultAsync(stoppingToken);
        if (marker is not null && !marker.GetValue("cleanupPending", false).AsBoolean)
            return 0;

        if (marker is null)
        {
            await MongoNotificationChannelBackfill.ValidateLegacyNamesAsync(context, stoppingToken);

            // An older build must refuse startup before any destination rows exist. Otherwise
            // it could edit or delete source rows after an interrupted copy.
            await context.SchemaSteps.UpdateOneAsync(
                markerFilter,
                Builders<BsonDocument>
                    .Update.SetOnInsert("cleanupPending", true)
                    .SetOnInsert("appliedAtUtc", DateTime.UtcNow)
                    .SetOnInsert("applicationVersion", ApplicationVersion),
                new UpdateOptions { IsUpsert = true },
                stoppingToken
            );
        }

        // A pending step repeats the copy. Upserts retain rows copied before an interruption,
        // including when cleanup has already dropped one of the source collections.
        int changed = await MongoNotificationChannelBackfill.CopyAsync(context, stoppingToken);
        changed += await MongoNotificationChannelBackfill.CompleteAsync(context, stoppingToken);
        await context.SchemaSteps.UpdateOneAsync(
            markerFilter,
            Builders<BsonDocument>.Update.Unset("cleanupPending"),
            cancellationToken: stoppingToken
        );
        return changed;
    }

    private static string ApplicationVersion { get; } =
        typeof(MongoStartupGuard)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
        ?? "unknown";
}
