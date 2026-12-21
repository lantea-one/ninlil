using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class AddNotificationChannels : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "NinlilDnsNotificationChannels",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                TargetUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                EventTypeNames = table.Column<string>(type: "text", nullable: true),
                AuthMode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                AuthCredentialsEncrypted = table.Column<string>(type: "text", nullable: true),
                HmacSigningSecretEncrypted = table.Column<string>(type: "text", nullable: true),
                PayloadTemplate = table.Column<string>(type: "text", nullable: true),
                PayloadContentType = table.Column<string>(type: "text", nullable: true),
                EmailRecipients = table.Column<string>(type: "text", nullable: true),
                EmailSubjectTemplate = table.Column<string>(type: "text", nullable: true),
                EmailBodyTemplate = table.Column<string>(type: "text", nullable: true),
                MaxDeliveryAttempts = table.Column<int>(type: "integer", nullable: false),
                IsDisabled = table.Column<bool>(type: "boolean", nullable: false),
                Comments = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                OriginatingNodeId = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsNotificationChannels", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "NinlilDnsNotificationDeliveries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                ChannelName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                ChannelKind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                EventTypeName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                Payload = table.Column<string>(type: "text", nullable: true),
                Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                AttemptCount = table.Column<int>(type: "integer", nullable: false),
                MaxAttempts = table.Column<int>(type: "integer", nullable: false),
                LastAttemptedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                NextRetryDueUtc = table.Column<long>(type: "bigint", nullable: true),
                LastHttpStatusCode = table.Column<int>(type: "integer", nullable: true),
                LastErrorMessage = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                CompletedAtUtc = table.Column<long>(type: "bigint", nullable: true),
                CreatedAtUtc = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsNotificationDeliveries", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsNotificationChannels_Kind_Name",
            table: "NinlilDnsNotificationChannels",
            columns: new[] { "Kind", "Name" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsNotificationChannels_Name",
            table: "NinlilDnsNotificationChannels",
            column: "Name",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsNotificationDeliveries_ChannelId_CreatedAtUtc_Id",
            table: "NinlilDnsNotificationDeliveries",
            columns: new[] { "ChannelId", "CreatedAtUtc", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsNotificationDeliveries_CompletedAtUtc",
            table: "NinlilDnsNotificationDeliveries",
            column: "CompletedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsNotificationDeliveries_Status_NextRetryDueUtc",
            table: "NinlilDnsNotificationDeliveries",
            columns: new[] { "Status", "NextRetryDueUtc" });

        migrationBuilder.Sql(
            """
            INSERT INTO "NinlilDnsNotificationChannels" ("Id", "Name", "TargetUrl", "EventTypeNames", "AuthMode", "AuthCredentialsEncrypted", "HmacSigningSecretEncrypted", "MaxDeliveryAttempts", "IsDisabled", "Comments", "CreatedAtUtc", "UpdatedAtUtc", "OriginatingNodeId", "Kind")
            SELECT "Id", "Name", "TargetUrl", "EventTypeNames", "AuthMode", "AuthCredentialsEncrypted", "HmacSigningSecretEncrypted", "MaxDeliveryAttempts", "IsDisabled", "Comments", "CreatedAtUtc", "UpdatedAtUtc", "OriginatingNodeId", 'Webhook'
            FROM "NinlilDnsWebhookSubscriptions";
            """
        );

        migrationBuilder.Sql(
            """
            INSERT INTO "NinlilDnsNotificationDeliveries" ("Id", "EventTypeName", "Status", "AttemptCount", "MaxAttempts", "CreatedAtUtc", "LastAttemptedAtUtc", "NextRetryDueUtc", "LastHttpStatusCode", "LastErrorMessage", "CompletedAtUtc", "ChannelId", "ChannelName", "Payload", "ChannelKind")
            SELECT "Id", "EventTypeName", "Status", "AttemptCount", "MaxAttempts", "CreatedAtUtc", "LastAttemptedAtUtc", "NextRetryDueUtc", "LastHttpStatusCode", "LastErrorMessage", "CompletedAtUtc", "SubscriptionId", "SubscriptionName", "PayloadJson", 'Webhook'
            FROM "NinlilDnsWebhookDeliveryAttempts";
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsRoleClaims"
            SET "ClaimValue" = 'notifications:read'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'webhooks:read';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsRoleClaims"
            SET "ClaimValue" = 'notifications:write'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'webhooks:write';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsRoleClaims"
            SET "ClaimValue" = 'notificationdeliverysettings:read'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'webhookdeliverysettings:read';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsRoleClaims"
            SET "ClaimValue" = 'notificationdeliverysettings:write'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'webhookdeliverysettings:write';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsUserClaims"
            SET "ClaimValue" = 'notifications:read'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'webhooks:read';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsUserClaims"
            SET "ClaimValue" = 'notifications:write'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'webhooks:write';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsUserClaims"
            SET "ClaimValue" = 'notificationdeliverysettings:read'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'webhookdeliverysettings:read';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsUserClaims"
            SET "ClaimValue" = 'notificationdeliverysettings:write'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'webhookdeliverysettings:write';
            """
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "NinlilDnsNotificationChannels");

        migrationBuilder.DropTable(
            name: "NinlilDnsNotificationDeliveries");

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsRoleClaims"
            SET "ClaimValue" = 'webhooks:read'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'notifications:read';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsRoleClaims"
            SET "ClaimValue" = 'webhooks:write'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'notifications:write';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsRoleClaims"
            SET "ClaimValue" = 'webhookdeliverysettings:read'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'notificationdeliverysettings:read';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsRoleClaims"
            SET "ClaimValue" = 'webhookdeliverysettings:write'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'notificationdeliverysettings:write';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsUserClaims"
            SET "ClaimValue" = 'webhooks:read'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'notifications:read';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsUserClaims"
            SET "ClaimValue" = 'webhooks:write'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'notifications:write';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsUserClaims"
            SET "ClaimValue" = 'webhookdeliverysettings:read'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'notificationdeliverysettings:read';
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsUserClaims"
            SET "ClaimValue" = 'webhookdeliverysettings:write'
            WHERE "ClaimType" = 'https://ninlil.one/claims/permission'
              AND "ClaimValue" = 'notificationdeliverysettings:write';
            """
        );
    }
}
