using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.MySql.Migrations;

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
                Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                Name = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Kind = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                TargetUrl = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                EventTypeNames = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                AuthMode = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                AuthCredentialsEncrypted = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                HmacSigningSecretEncrypted = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                PayloadTemplate = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                PayloadContentType = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                EmailRecipients = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                EmailSubjectTemplate = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                EmailBodyTemplate = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                MaxDeliveryAttempts = table.Column<int>(type: "int", nullable: false),
                IsDisabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                Comments = table.Column<string>(type: "varchar(4096)", maxLength: 4096, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                OriginatingNodeId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsNotificationChannels", x => x.Id);
            })
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "NinlilDnsNotificationDeliveries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                ChannelId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                ChannelName = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                ChannelKind = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                EventTypeName = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Payload = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                AttemptCount = table.Column<int>(type: "int", nullable: false),
                MaxAttempts = table.Column<int>(type: "int", nullable: false),
                LastAttemptedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                NextRetryDueUtc = table.Column<long>(type: "bigint", nullable: true),
                LastHttpStatusCode = table.Column<int>(type: "int", nullable: true),
                LastErrorMessage = table.Column<string>(type: "varchar(4096)", maxLength: 4096, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                CompletedAtUtc = table.Column<long>(type: "bigint", nullable: true),
                CreatedAtUtc = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsNotificationDeliveries", x => x.Id);
            })
            .Annotation("MySql:CharSet", "utf8mb4");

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
            INSERT INTO `NinlilDnsNotificationChannels` (`Id`, `Name`, `TargetUrl`, `EventTypeNames`, `AuthMode`, `AuthCredentialsEncrypted`, `HmacSigningSecretEncrypted`, `MaxDeliveryAttempts`, `IsDisabled`, `Comments`, `CreatedAtUtc`, `UpdatedAtUtc`, `OriginatingNodeId`, `Kind`)
            SELECT `Id`, `Name`, `TargetUrl`, `EventTypeNames`, `AuthMode`, `AuthCredentialsEncrypted`, `HmacSigningSecretEncrypted`, `MaxDeliveryAttempts`, `IsDisabled`, `Comments`, `CreatedAtUtc`, `UpdatedAtUtc`, `OriginatingNodeId`, 'Webhook'
            FROM `NinlilDnsWebhookSubscriptions`;
            """
        );

        migrationBuilder.Sql(
            """
            INSERT INTO `NinlilDnsNotificationDeliveries` (`Id`, `EventTypeName`, `Status`, `AttemptCount`, `MaxAttempts`, `CreatedAtUtc`, `LastAttemptedAtUtc`, `NextRetryDueUtc`, `LastHttpStatusCode`, `LastErrorMessage`, `CompletedAtUtc`, `ChannelId`, `ChannelName`, `Payload`, `ChannelKind`)
            SELECT `Id`, `EventTypeName`, `Status`, `AttemptCount`, `MaxAttempts`, `CreatedAtUtc`, `LastAttemptedAtUtc`, `NextRetryDueUtc`, `LastHttpStatusCode`, `LastErrorMessage`, `CompletedAtUtc`, `SubscriptionId`, `SubscriptionName`, `PayloadJson`, 'Webhook'
            FROM `NinlilDnsWebhookDeliveryAttempts`;
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsRoleClaims`
            SET `ClaimValue` = 'notifications:read'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('webhooks:read' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsRoleClaims`
            SET `ClaimValue` = 'notifications:write'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('webhooks:write' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsRoleClaims`
            SET `ClaimValue` = 'notificationdeliverysettings:read'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('webhookdeliverysettings:read' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsRoleClaims`
            SET `ClaimValue` = 'notificationdeliverysettings:write'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('webhookdeliverysettings:write' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsUserClaims`
            SET `ClaimValue` = 'notifications:read'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('webhooks:read' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsUserClaims`
            SET `ClaimValue` = 'notifications:write'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('webhooks:write' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsUserClaims`
            SET `ClaimValue` = 'notificationdeliverysettings:read'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('webhookdeliverysettings:read' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsUserClaims`
            SET `ClaimValue` = 'notificationdeliverysettings:write'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('webhookdeliverysettings:write' AS BINARY);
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
            UPDATE `NinlilDnsRoleClaims`
            SET `ClaimValue` = 'webhooks:read'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('notifications:read' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsRoleClaims`
            SET `ClaimValue` = 'webhooks:write'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('notifications:write' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsRoleClaims`
            SET `ClaimValue` = 'webhookdeliverysettings:read'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('notificationdeliverysettings:read' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsRoleClaims`
            SET `ClaimValue` = 'webhookdeliverysettings:write'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('notificationdeliverysettings:write' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsUserClaims`
            SET `ClaimValue` = 'webhooks:read'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('notifications:read' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsUserClaims`
            SET `ClaimValue` = 'webhooks:write'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('notifications:write' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsUserClaims`
            SET `ClaimValue` = 'webhookdeliverysettings:read'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('notificationdeliverysettings:read' AS BINARY);
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsUserClaims`
            SET `ClaimValue` = 'webhookdeliverysettings:write'
            WHERE CAST(`ClaimType` AS BINARY) = CAST('https://ninlil.one/claims/permission' AS BINARY)
              AND CAST(`ClaimValue` AS BINARY) = CAST('notificationdeliverysettings:write' AS BINARY);
            """
        );
    }
}
