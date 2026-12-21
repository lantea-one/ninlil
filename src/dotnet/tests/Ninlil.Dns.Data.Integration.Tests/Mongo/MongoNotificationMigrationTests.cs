using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Exceptions;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Data.MongoDb;
using Ninlil.Dns.Data.MongoDb.Maintenance;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Mongo;

/// <summary>
///     Exercises the notification schema step against a replica set seeded with webhook
///     subscriptions, delivery history and permission claims in their stored BSON shape.
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoNotificationMigrationTests(MongoDbEngineFixture fixture)
{
    /// <summary>Startup preserves IDs and delivery state and rewrites only permission claims.</summary>
    [Fact]
    public async Task RunAsync_WithLegacyWebhooks_MovesHistoryAndPermissionClaimsOnce()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        NinlilDnsMongoContext context =
            database.Services.GetRequiredService<NinlilDnsMongoContext>();
        MigratedWebhook webhook = new();
        BsonBinaryData subscriptionId = new(Guid.NewGuid(), GuidRepresentation.Standard);
        BsonBinaryData deliveryId = new(Guid.NewGuid(), GuidRepresentation.Standard);
        IMongoCollection<BsonDocument> subscriptions = context.Database.GetCollection<BsonDocument>(
            "NinlilDnsWebhookSubscriptions"
        );
        IMongoCollection<BsonDocument> attempts = context.Database.GetCollection<BsonDocument>(
            "NinlilDnsWebhookDeliveryAttempts"
        );
        await subscriptions.InsertOneAsync(
            new BsonDocument
            {
                { "_id", subscriptionId },
                { "Name", "Existing webhook" },
                { "TargetUrl", "https://example.test/hooks" },
                { "AuthMode", "Bearer" },
                { "AuthCredentialsEncrypted", webhook.Credentials },
                { "HmacSigningSecretEncrypted", webhook.SigningSecret },
                {
                    "EventTypeNames",
                    new BsonArray { "DnsZoneChanged" }
                },
            }
        );
        DateTimeOffset dueAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        BsonDocument dateField = new();
        using (BsonDocumentWriter writer = new(dateField))
        {
            writer.WriteStartDocument();
            writer.WriteName("value");
            BsonSerializer
                .LookupSerializer<DateTimeOffset>()
                .Serialize(BsonSerializationContext.CreateRoot(writer), dueAt);
            writer.WriteEndDocument();
        }
        await attempts.InsertOneAsync(
            new BsonDocument
            {
                { "_id", deliveryId },
                { "SubscriptionId", subscriptionId },
                { "SubscriptionName", "Existing webhook" },
                { "PayloadJson", "{\"event\":1}" },
                { "Status", "Pending" },
                { "AttemptCount", 2 },
                { "NextRetryDueUtc", dateField["value"] },
            }
        );

        string[] claimCollections = ["NinlilDnsRoleClaims", "NinlilDnsUserClaims"];
        string[] oldPermissions =
        [
            "webhooks:read",
            "webhooks:write",
            "webhookdeliverysettings:read",
            "webhookdeliverysettings:write",
        ];
        const string permissionType = "https://ninlil.one/claims/permission";
        foreach (string collection in claimCollections)
        {
            IMongoCollection<BsonDocument> claims = context.Database.GetCollection<BsonDocument>(
                collection
            );
            List<BsonDocument> entries = oldPermissions
                .Select(value => new BsonDocument
                {
                    { "ClaimType", permissionType },
                    { "ClaimValue", value },
                })
                .ToList();
            entries.Add(
                new BsonDocument { { "ClaimType", "other" }, { "ClaimValue", "webhooks:write" } }
            );
            await claims.InsertManyAsync(entries);
        }

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);
        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        BsonDocument channel = Assert.Single(
            await context
                .Database.GetCollection<BsonDocument>("NinlilDnsNotificationChannels")
                .Find(_ => true)
                .ToListAsync()
        );
        Assert.Equal(subscriptionId, channel["_id"]);
        Assert.Equal("Webhook", channel["Kind"].AsString);
        Assert.Equal("https://example.test/hooks", channel["TargetUrl"].AsString);
        Assert.Equal("Bearer", channel["AuthMode"].AsString);
        Assert.Equal(webhook.Credentials, channel["AuthCredentialsEncrypted"].AsString);
        Assert.Equal(webhook.SigningSecret, channel["HmacSigningSecretEncrypted"].AsString);
        Assert.Equal(
            "DnsZoneChanged",
            Assert.Single(channel["EventTypeNames"].AsBsonArray).AsString
        );

        BsonDocument delivery = Assert.Single(
            await context
                .Database.GetCollection<BsonDocument>("NinlilDnsNotificationDeliveries")
                .Find(_ => true)
                .ToListAsync()
        );
        Assert.Equal(deliveryId, delivery["_id"]);
        Assert.Equal(subscriptionId, delivery["ChannelId"]);
        Assert.Equal("Webhook", delivery["ChannelKind"].AsString);
        Assert.Equal("Existing webhook", delivery["ChannelName"].AsString);
        Assert.Equal("{\"event\":1}", delivery["Payload"].AsString);
        Assert.Equal("Pending", delivery["Status"].AsString);
        Assert.Equal(2, delivery["AttemptCount"].AsInt32);
        Assert.Equal(dateField["value"], delivery["NextRetryDueUtc"]);

        NotificationChannelEntity typedChannel = await context
            .NotificationChannels.Find(_ => true)
            .SingleAsync();
        NotificationDeliveryEntity typedDelivery = await context
            .NotificationDeliveries.Find(_ => true)
            .SingleAsync();
        Assert.Equal(WebhookAuthModeEnum.Bearer, typedChannel.AuthMode);
        await webhook.AssertDeliveryAsync(typedChannel);
        Assert.Equal(dueAt, typedDelivery.NextRetryDueUtc);
        Assert.False(delivery.Contains("SubscriptionId"));
        Assert.False(delivery.Contains("SubscriptionName"));
        Assert.False(delivery.Contains("PayloadJson"));

        foreach (string collection in claimCollections)
        {
            List<BsonDocument> claims = await context
                .Database.GetCollection<BsonDocument>(collection)
                .Find(_ => true)
                .ToListAsync();
            Assert.Equal(
                new[]
                {
                    "notificationdeliverysettings:read",
                    "notificationdeliverysettings:write",
                    "notifications:read",
                    "notifications:write",
                },
                claims
                    .Where(claim => claim["ClaimType"].AsString == permissionType)
                    .Select(claim => claim["ClaimValue"].AsString)
                    .Order(StringComparer.Ordinal)
            );
            Assert.Equal(
                "webhooks:write",
                Assert
                    .Single(claims, claim => claim["ClaimType"].AsString == "other")["ClaimValue"]
                    .AsString
            );
        }

        using IAsyncCursor<string> collections = await context.Database.ListCollectionNamesAsync();
        List<string> names = await collections.ToListAsync();
        Assert.DoesNotContain("NinlilDnsWebhookSubscriptions", names);
        Assert.DoesNotContain("NinlilDnsWebhookDeliveryAttempts", names);
        Assert.Equal(
            1,
            await context.SchemaSteps.CountDocumentsAsync(
                Builders<BsonDocument>.Filter.Eq(
                    "_id",
                    "NotificationChannelsReplaceWebhookSubscriptions"
                )
            )
        );
    }

    /// <summary>A recorded pending marker resumes cleanup without requiring legacy subscriptions.</summary>
    [Fact]
    public async Task RunAsync_WithPendingNotificationCleanup_ResumesAndFinalizesTheMarker()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        NinlilDnsMongoContext context =
            database.Services.GetRequiredService<NinlilDnsMongoContext>();
        const string step = "NotificationChannelsReplaceWebhookSubscriptions";
        await context.SchemaSteps.InsertOneAsync(
            new BsonDocument { { "_id", step }, { "cleanupPending", true } }
        );
        IMongoCollection<BsonDocument> claims = context.Database.GetCollection<BsonDocument>(
            "NinlilDnsRoleClaims"
        );
        await claims.InsertOneAsync(
            new BsonDocument
            {
                { "ClaimType", "https://ninlil.one/claims/permission" },
                { "ClaimValue", "webhooks:read" },
            }
        );

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        Assert.Equal(
            "notifications:read",
            (await claims.Find(_ => true).SingleAsync())["ClaimValue"].AsString
        );
        BsonDocument marker = await context
            .SchemaSteps.Find(Builders<BsonDocument>.Filter.Eq("_id", step))
            .SingleAsync();
        Assert.False(marker.Contains("cleanupPending"));

        await claims.UpdateOneAsync(
            _ => true,
            Builders<BsonDocument>.Update.Set("ClaimValue", "webhooks:read")
        );
        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);
        Assert.Equal(
            "webhooks:read",
            (await claims.Find(_ => true).SingleAsync())["ClaimValue"].AsString
        );
    }

    /// <summary>A pending marker resumes partial copies even if one source has been dropped.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_WithInterruptedNotificationCopy_CompletesMissingRows(
        bool subscriptionsAlreadyDropped
    )
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        NinlilDnsMongoContext context =
            database.Services.GetRequiredService<NinlilDnsMongoContext>();
        const string step = "NotificationChannelsReplaceWebhookSubscriptions";
        await context.SchemaSteps.InsertOneAsync(
            new BsonDocument { { "_id", step }, { "cleanupPending", true } }
        );

        Guid channelId = Guid.NewGuid();
        BsonBinaryData storedId = new(channelId, GuidRepresentation.Standard);
        IMongoCollection<BsonDocument> subscriptions = context.Database.GetCollection<BsonDocument>(
            "NinlilDnsWebhookSubscriptions"
        );
        if (!subscriptionsAlreadyDropped)
        {
            await subscriptions.InsertManyAsync([
                new BsonDocument { { "_id", storedId }, { "Name", "Copied" } },
                new BsonDocument
                {
                    { "_id", new BsonBinaryData(Guid.NewGuid(), GuidRepresentation.Standard) },
                    { "Name", "Pending" },
                },
            ]);
        }

        await context.NotificationChannels.InsertOneAsync(
            new NotificationChannelEntity
            {
                Id = channelId,
                Name = "Copied",
                Comments = "Preserve",
            }
        );
        IMongoCollection<BsonDocument> deliveries = context.Database.GetCollection<BsonDocument>(
            "NinlilDnsWebhookDeliveryAttempts"
        );
        await deliveries.InsertOneAsync(
            new BsonDocument
            {
                { "_id", new BsonBinaryData(Guid.NewGuid(), GuidRepresentation.Standard) },
                { "SubscriptionId", storedId },
                { "SubscriptionName", "Copied" },
                { "PayloadJson", "{}" },
            }
        );

        await MongoStartupGuard.RunAsync(context, NullLogger.Instance);

        List<NotificationChannelEntity> channels = await context
            .NotificationChannels.Find(_ => true)
            .ToListAsync();
        Assert.Equal(
            subscriptionsAlreadyDropped ? ["Copied"] : new[] { "Copied", "Pending" },
            channels.Select(channel => channel.Name).Order(StringComparer.Ordinal)
        );
        Assert.Equal(
            "Preserve",
            Assert.Single(channels, channel => channel.Id == channelId).Comments
        );
        NotificationDeliveryEntity delivery = await context
            .NotificationDeliveries.Find(_ => true)
            .SingleAsync();
        Assert.Equal(channelId, delivery.ChannelId);
        Assert.Equal("{}", delivery.Payload);

        using IAsyncCursor<string> collections = await context.Database.ListCollectionNamesAsync();
        List<string> names = await collections.ToListAsync();
        Assert.DoesNotContain("NinlilDnsWebhookSubscriptions", names);
        Assert.DoesNotContain("NinlilDnsWebhookDeliveryAttempts", names);
    }

    /// <summary>Duplicate legacy channel names block the upgrade before any source rows are removed.</summary>
    [Fact]
    public async Task RunAsync_WithDuplicateLegacySubscriptionNames_RefusesAndKeepsBoth()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        NinlilDnsMongoContext context =
            database.Services.GetRequiredService<NinlilDnsMongoContext>();
        IMongoCollection<BsonDocument> subscriptions = context.Database.GetCollection<BsonDocument>(
            "NinlilDnsWebhookSubscriptions"
        );
        await subscriptions.InsertManyAsync([
            new BsonDocument("Name", "duplicate"),
            new BsonDocument("Name", "duplicate"),
        ]);

        DatabaseStartupRefusedException error =
            await Assert.ThrowsAsync<DatabaseStartupRefusedException>(() =>
                MongoStartupGuard.RunAsync(context, NullLogger.Instance)
            );
        Assert.Contains("duplicate names", error.Message);
        Assert.Equal(2, await subscriptions.CountDocumentsAsync(_ => true));
        Assert.Equal(
            0,
            await context.SchemaSteps.CountDocumentsAsync(
                Builders<BsonDocument>.Filter.Eq(
                    "_id",
                    "NotificationChannelsReplaceWebhookSubscriptions"
                )
            )
        );
    }
}
