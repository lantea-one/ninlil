using MongoDB.Bson;
using MongoDB.Driver;
using Ninlil.Dns.Data.Abstractions.Exceptions;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Maintenance;

/// <summary>
///     Copies webhook subscriptions and delivery history into the notification collections.
///     Startup records the schema step before this backfill copies documents, rewrites
///     permission values and retires the source collections.
/// </summary>
internal static class MongoNotificationChannelBackfill
{
    private const string LegacySubscriptions = "NinlilDnsWebhookSubscriptions";
    private const string LegacyAttempts = "NinlilDnsWebhookDeliveryAttempts";
    private const string PermissionClaimType = "https://ninlil.one/claims/permission";

    /// <summary>Checks whether the existing subscriptions can satisfy the unique name index.</summary>
    internal static async Task ValidateLegacyNamesAsync(
        NinlilDnsMongoContext context,
        CancellationToken stoppingToken
    )
    {
        IMongoCollection<BsonDocument> subscriptions = context.Database.GetCollection<BsonDocument>(
            LegacySubscriptions
        );
        BsonDocument duplicate = await subscriptions
            .Aggregate()
            .Group(
                new BsonDocument { { "_id", "$Name" }, { "count", new BsonDocument("$sum", 1) } }
            )
            .Match(new BsonDocument("count", new BsonDocument("$gt", 1)))
            .Limit(1)
            .FirstOrDefaultAsync(stoppingToken);
        if (duplicate is not null)
            throw new DatabaseStartupRefusedException(
                "The legacy MongoDB webhook subscriptions contain duplicate names. "
                    + "Give every subscription a unique name in the current database or in a restored "
                    + "pre-upgrade backup, then restart Ninlil. No webhook subscriptions are deleted."
            );
    }

    /// <summary>
    ///     Copies raw BSON so the identifiers, timestamps and persisted secret values stay intact.
    /// </summary>
    internal static async Task<int> CopyAsync(
        NinlilDnsMongoContext context,
        CancellationToken stoppingToken
    )
    {
        await MongoIndexCatalog.EnsureNotificationChannelIndexesAsync(context, stoppingToken);
        int copied = await CopyCollectionAsync(
            context.Database.GetCollection<BsonDocument>(LegacySubscriptions),
            context.Database.GetCollection<BsonDocument>(
                context.NotificationChannels.CollectionNamespace.CollectionName
            ),
            channel => channel["Kind"] = "Webhook",
            stoppingToken
        );
        copied += await CopyCollectionAsync(
            context.Database.GetCollection<BsonDocument>(LegacyAttempts),
            context.Database.GetCollection<BsonDocument>(
                context.NotificationDeliveries.CollectionNamespace.CollectionName
            ),
            delivery =>
            {
                Rename(delivery, "SubscriptionId", "ChannelId");
                Rename(delivery, "SubscriptionName", "ChannelName");
                Rename(delivery, "PayloadJson", "Payload");
                delivery["ChannelKind"] = "Webhook";
            },
            stoppingToken
        );
        return copied;
    }

    /// <summary>
    ///     Renames stored permissions and drops the legacy collections after the schema marker
    ///     prevents older builds from reopening the database. Repeating cleanup is safe.
    /// </summary>
    internal static async Task<int> CompleteAsync(
        NinlilDnsMongoContext context,
        CancellationToken stoppingToken
    )
    {
        (string Old, string New)[] permissions =
        [
            ("webhooks:read", "notifications:read"),
            ("webhooks:write", "notifications:write"),
            ("webhookdeliverysettings:read", "notificationdeliverysettings:read"),
            ("webhookdeliverysettings:write", "notificationdeliverysettings:write"),
        ];
        string[] claimCollections =
        [
            context.RoleClaims.CollectionNamespace.CollectionName,
            context.UserClaims.CollectionNamespace.CollectionName,
        ];
        int changed = 0;
        foreach (string name in claimCollections)
        {
            IMongoCollection<BsonDocument> claims = context.Database.GetCollection<BsonDocument>(
                name
            );
            foreach ((string oldValue, string newValue) in permissions)
            {
                FilterDefinitionBuilder<BsonDocument> filter = Builders<BsonDocument>.Filter;
                UpdateResult result = await claims.UpdateManyAsync(
                    filter.Eq("ClaimType", PermissionClaimType) & filter.Eq("ClaimValue", oldValue),
                    Builders<BsonDocument>.Update.Set("ClaimValue", newValue),
                    cancellationToken: stoppingToken
                );
                changed += (int)result.ModifiedCount;
            }
        }

        await context.Database.DropCollectionAsync(LegacySubscriptions, stoppingToken);
        await context.Database.DropCollectionAsync(LegacyAttempts, stoppingToken);
        return changed;
    }

    private static async Task<int> CopyCollectionAsync(
        IMongoCollection<BsonDocument> source,
        IMongoCollection<BsonDocument> target,
        Action<BsonDocument> convert,
        CancellationToken stoppingToken
    )
    {
        using IAsyncCursor<BsonDocument> cursor = await source.FindAsync(
            FilterDefinition<BsonDocument>.Empty,
            new FindOptions<BsonDocument, BsonDocument> { BatchSize = 256 },
            stoppingToken
        );
        int copied = 0;
        while (await cursor.MoveNextAsync(stoppingToken))
        {
            List<WriteModel<BsonDocument>> writes = [];
            foreach (BsonDocument document in cursor.Current)
            {
                convert(document);
                BsonValue id = document["_id"];
                document.Remove("_id");

                // A repeated copy leaves replacement documents and their newer writes intact.
                writes.Add(
                    new UpdateOneModel<BsonDocument>(
                        Builders<BsonDocument>.Filter.Eq("_id", id),
                        new BsonDocument("$setOnInsert", document)
                    )
                    {
                        IsUpsert = true,
                    }
                );
            }

            if (writes.Count == 0)
                continue;

            BulkWriteResult<BsonDocument> result = await target.BulkWriteAsync(
                writes,
                cancellationToken: stoppingToken
            );
            copied += result.Upserts.Count;
        }
        return copied;
    }

    private static void Rename(BsonDocument document, string source, string target)
    {
        if (document.TryGetValue(source, out BsonValue value))
        {
            document[target] = value;
            document.Remove(source);
        }
    }
}
