using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>
///     Exercises the channel upgrade and rollback with raw legacy rows on each relational engine.
///     Stored identifiers, credentials, retry history and permissions must survive both directions.
/// </summary>
public abstract class NotificationChannelMigrationTestsBase(EngineFixtureBase fixture)
{
    private const string Permission = "https://ninlil.one/claims/permission";
    private const string Target = "https://receiver.example/events";
    private static readonly DateTimeOffset Created = new(2026, 10, 9, 8, 0, 0, 123, TimeSpan.Zero);

    private string Quote(string name) =>
        fixture.Engine switch
        {
            StorageEngineEnum.MySql => $"`{name}`",
            StorageEngineEnum.SqlServer => $"[{name}]",
            _ => $"\"{name}\"",
        };

    private Task InsertAsync(
        NinlilDnsContext context,
        string table,
        string columns,
        params object[] values
    )
    {
        // Only test-owned schema identifiers go into the SQL. The provider binds the row values.
        string names = string.Join(", ", columns.Split(' ').Select(Quote));
        string parameters = string.Join(
            ", ",
            Enumerable.Range(0, values.Length).Select(i => "{" + i + "}")
        );
        string sql = $"INSERT INTO {Quote("NinlilDns" + table)} ({names}) VALUES ({parameters})";
        return context.Database.ExecuteSqlRawAsync(sql, values);
    }

    /// <summary>
    ///     An upgrade copies a subscription and its delivery and renames only permission claims.
    /// </summary>
    [Fact]
    public async Task Migrate_WithSubscriptionAndClaims_PreservesDeliveryAndPermissions()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        await using NinlilDnsContext context = database.CreateContext();
        List<string> migrations = [.. context.Database.GetMigrations()];
        int index = migrations.FindIndex(name => name.EndsWith("_AddNotificationChannels"));
        Assert.True(index > 0, "AddNotificationChannels is missing from the provider's assembly.");
        string before = migrations[index - 1];
        IMigrator migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(before);
        MigratedWebhook webhook = new();
        Guid channel = Guid.NewGuid();
        Guid delivery = Guid.NewGuid();
        Guid role = Guid.NewGuid();
        await InsertAsync(
            context,
            "WebhookSubscriptions",
            "Id Name CreatedAtUtc TargetUrl EventTypeNames AuthMode AuthCredentialsEncrypted HmacSigningSecretEncrypted MaxDeliveryAttempts IsDisabled",
            channel,
            "operator",
            Created,
            Target,
            "[\"DnsZoneChanged\"]",
            "Bearer",
            webhook.Credentials,
            webhook.SigningSecret,
            3,
            false
        );
        await InsertAsync(
            context,
            "WebhookDeliveryAttempts",
            "Id CreatedAtUtc SubscriptionId SubscriptionName EventTypeName PayloadJson Status AttemptCount MaxAttempts NextRetryDueUtc",
            delivery,
            Created.UtcTicks,
            channel,
            "operator",
            "DnsZoneChanged",
            "{}",
            "Pending",
            1,
            3,
            Created.AddMinutes(1).UtcTicks
        );
        await InsertAsync(
            context,
            "Roles",
            "Id Name NormalizedName CreatedAtUtc",
            role,
            "operator",
            "OPERATOR",
            Created
        );
        foreach (string value in new[] { "webhooks:write", "webhookdeliverysettings:read" })
        {
            await InsertAsync(
                context,
                "RoleClaims",
                "Id RoleId ClaimType ClaimValue CreatedAtUtc",
                Guid.NewGuid(),
                role,
                Permission,
                value,
                Created
            );
        }
        await InsertAsync(
            context,
            "RoleClaims",
            "Id RoleId ClaimType ClaimValue CreatedAtUtc",
            Guid.NewGuid(),
            role,
            "unrelated",
            "webhooks:write",
            Created
        );
        Guid user = Guid.NewGuid();
        context.Users.Add(
            new UserEntity
            {
                Id = user,
                UserName = "reviewer",
                NormalizedUserName = "REVIEWER",
                CreatedAtUtc = Created,
            }
        );
        await context.SaveChangesAsync();
        foreach (string value in new[] { "webhooks:read", "webhookdeliverysettings:write" })
        {
            await InsertAsync(
                context,
                "UserClaims",
                "Id UserId ClaimType ClaimValue CreatedAtUtc",
                Guid.NewGuid(),
                user,
                Permission,
                value,
                Created
            );
        }

        await context.Database.MigrateAsync();
        await AssertConvertedAsync(context, channel, delivery, role, user, webhook);

        // Downgrade restores only webhooks. A different channel kind has no legacy equivalent.
        context.NotificationChannels.Add(
            new NotificationChannelEntity
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = Created,
                Name = "mail",
                Kind = NotificationChannelKindEnum.Email,
                EmailRecipients = ["operator@example.org"],
            }
        );
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        await migrator.MigrateAsync(before);
        Assert.Equal(
            ["webhookdeliverysettings:read", "webhooks:write"],
            await context
                .RoleClaims.Where(c => c.RoleId == role && c.ClaimType == Permission)
                .Select(c => c.ClaimValue)
                .OrderBy(v => v)
                .ToListAsync()
        );
        Assert.Equal(
            ["webhookdeliverysettings:write", "webhooks:read"],
            await context
                .UserClaims.Where(c => c.UserId == user)
                .Select(c => c.ClaimValue)
                .OrderBy(v => v)
                .ToListAsync()
        );
        await context.Database.MigrateAsync();
        await AssertConvertedAsync(context, channel, delivery, role, user, webhook);
    }

    private static async Task AssertConvertedAsync(
        NinlilDnsContext context,
        Guid channelId,
        Guid deliveryId,
        Guid role,
        Guid user,
        MigratedWebhook webhook
    )
    {
        NotificationChannelEntity channel = await context
            .NotificationChannels.AsNoTracking()
            .SingleAsync();
        Assert.Equal(channelId, channel.Id);
        Assert.Equal(NotificationChannelKindEnum.Webhook, channel.Kind);
        Assert.Equal(Target, channel.TargetUrl);
        Assert.Equal(["DnsZoneChanged"], channel.EventTypeNames);
        Assert.Equal(WebhookAuthModeEnum.Bearer, channel.AuthMode);
        await webhook.AssertDeliveryAsync(channel);
        NotificationDeliveryEntity delivery = await context
            .NotificationDeliveries.AsNoTracking()
            .SingleAsync();
        Assert.Equal(deliveryId, delivery.Id);
        Assert.Equal(channel.Id, delivery.ChannelId);
        Assert.Equal(channel.Name, delivery.ChannelName);
        Assert.Equal(channel.Kind, delivery.ChannelKind);
        Assert.Equal("{}", delivery.Payload);
        Assert.Equal(Created, delivery.CreatedAtUtc);
        Assert.Equal(Created.AddMinutes(1), delivery.NextRetryDueUtc);
        Assert.Equal(NotificationDeliveryStatusEnum.Pending, delivery.Status);
        Assert.Equal(1, delivery.AttemptCount);
        Assert.Equal(3, delivery.MaxAttempts);
        Assert.Equal(
            ["notificationdeliverysettings:read", "notifications:write"],
            await context
                .RoleClaims.Where(c => c.RoleId == role && c.ClaimType == Permission)
                .Select(c => c.ClaimValue)
                .OrderBy(v => v)
                .ToListAsync()
        );
        Assert.Equal(
            ["notificationdeliverysettings:write", "notifications:read"],
            await context
                .UserClaims.Where(c => c.UserId == user)
                .Select(c => c.ClaimValue)
                .OrderBy(v => v)
                .ToListAsync()
        );
        Assert.Equal(
            "webhooks:write",
            await context
                .RoleClaims.Where(c => c.RoleId == role && c.ClaimType == "unrelated")
                .Select(c => c.ClaimValue)
                .SingleAsync()
        );
    }
}
