using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.SqlServer.Migrations;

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
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Name = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false),
                Kind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                TargetUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                EventTypeNames = table.Column<string>(type: "nvarchar(max)", nullable: true),
                AuthMode = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                AuthCredentialsEncrypted = table.Column<string>(type: "nvarchar(max)", nullable: true),
                HmacSigningSecretEncrypted = table.Column<string>(type: "nvarchar(max)", nullable: true),
                PayloadTemplate = table.Column<string>(type: "nvarchar(max)", nullable: true),
                PayloadContentType = table.Column<string>(type: "nvarchar(max)", nullable: true),
                EmailRecipients = table.Column<string>(type: "nvarchar(max)", nullable: true),
                EmailSubjectTemplate = table.Column<string>(type: "nvarchar(max)", nullable: true),
                EmailBodyTemplate = table.Column<string>(type: "nvarchar(max)", nullable: true),
                MaxDeliveryAttempts = table.Column<int>(type: "int", nullable: false),
                IsDisabled = table.Column<bool>(type: "bit", nullable: false),
                Comments = table.Column<string>(type: "nvarchar(max)", maxLength: 4096, nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                OriginatingNodeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsNotificationChannels", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "NinlilDnsNotificationDeliveries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ChannelId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ChannelName = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                ChannelKind = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                EventTypeName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                Payload = table.Column<string>(type: "nvarchar(max)", nullable: true),
                Status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                AttemptCount = table.Column<int>(type: "int", nullable: false),
                MaxAttempts = table.Column<int>(type: "int", nullable: false),
                LastAttemptedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                NextRetryDueUtc = table.Column<long>(type: "bigint", nullable: true),
                LastHttpStatusCode = table.Column<int>(type: "int", nullable: true),
                LastErrorMessage = table.Column<string>(type: "nvarchar(max)", maxLength: 4096, nullable: true),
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
            INSERT INTO [NinlilDnsNotificationChannels] ([Id], [Name], [TargetUrl], [EventTypeNames], [AuthMode], [AuthCredentialsEncrypted], [HmacSigningSecretEncrypted], [MaxDeliveryAttempts], [IsDisabled], [Comments], [CreatedAtUtc], [UpdatedAtUtc], [OriginatingNodeId], [Kind])
            SELECT [Id], [Name], [TargetUrl], [EventTypeNames], [AuthMode], [AuthCredentialsEncrypted], [HmacSigningSecretEncrypted], [MaxDeliveryAttempts], [IsDisabled], [Comments], [CreatedAtUtc], [UpdatedAtUtc], [OriginatingNodeId], 'Webhook'
            FROM [NinlilDnsWebhookSubscriptions];
            """
        );

        migrationBuilder.Sql(
            """
            INSERT INTO [NinlilDnsNotificationDeliveries] ([Id], [EventTypeName], [Status], [AttemptCount], [MaxAttempts], [CreatedAtUtc], [LastAttemptedAtUtc], [NextRetryDueUtc], [LastHttpStatusCode], [LastErrorMessage], [CompletedAtUtc], [ChannelId], [ChannelName], [Payload], [ChannelKind])
            SELECT [Id], [EventTypeName], [Status], [AttemptCount], [MaxAttempts], [CreatedAtUtc], [LastAttemptedAtUtc], [NextRetryDueUtc], [LastHttpStatusCode], [LastErrorMessage], [CompletedAtUtc], [SubscriptionId], [SubscriptionName], [PayloadJson], 'Webhook'
            FROM [NinlilDnsWebhookDeliveryAttempts];
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsRoleClaims]
            SET [ClaimValue] = 'notifications:read'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'webhooks:read');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsRoleClaims]
            SET [ClaimValue] = 'notifications:write'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'webhooks:write');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsRoleClaims]
            SET [ClaimValue] = 'notificationdeliverysettings:read'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'webhookdeliverysettings:read');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsRoleClaims]
            SET [ClaimValue] = 'notificationdeliverysettings:write'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'webhookdeliverysettings:write');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsUserClaims]
            SET [ClaimValue] = 'notifications:read'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'webhooks:read');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsUserClaims]
            SET [ClaimValue] = 'notifications:write'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'webhooks:write');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsUserClaims]
            SET [ClaimValue] = 'notificationdeliverysettings:read'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'webhookdeliverysettings:read');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsUserClaims]
            SET [ClaimValue] = 'notificationdeliverysettings:write'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'webhookdeliverysettings:write');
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
            UPDATE [NinlilDnsRoleClaims]
            SET [ClaimValue] = 'webhooks:read'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'notifications:read');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsRoleClaims]
            SET [ClaimValue] = 'webhooks:write'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'notifications:write');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsRoleClaims]
            SET [ClaimValue] = 'webhookdeliverysettings:read'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'notificationdeliverysettings:read');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsRoleClaims]
            SET [ClaimValue] = 'webhookdeliverysettings:write'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'notificationdeliverysettings:write');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsUserClaims]
            SET [ClaimValue] = 'webhooks:read'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'notifications:read');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsUserClaims]
            SET [ClaimValue] = 'webhooks:write'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'notifications:write');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsUserClaims]
            SET [ClaimValue] = 'webhookdeliverysettings:read'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'notificationdeliverysettings:read');
            """
        );

        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsUserClaims]
            SET [ClaimValue] = 'webhookdeliverysettings:write'
            WHERE CONVERT(varbinary(max), [ClaimType]) = CONVERT(varbinary(max), N'https://ninlil.one/claims/permission')
              AND CONVERT(varbinary(max), [ClaimValue]) = CONVERT(varbinary(max), N'notificationdeliverysettings:write');
            """
        );
    }
}
