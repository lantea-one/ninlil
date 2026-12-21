using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.MySql.Migrations;

/// <inheritdoc />
public partial class RemoveWebhookSubscriptions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "NinlilDnsWebhookDeliveryAttempts");

        migrationBuilder.DropTable(
            name: "NinlilDnsWebhookSubscriptions");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "NinlilDnsWebhookDeliveryAttempts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                AttemptCount = table.Column<int>(type: "int", nullable: false),
                CompletedAtUtc = table.Column<long>(type: "bigint", nullable: true),
                CreatedAtUtc = table.Column<long>(type: "bigint", nullable: false),
                EventTypeName = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                LastAttemptedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true),
                LastErrorMessage = table.Column<string>(type: "varchar(4096)", maxLength: 4096, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                LastHttpStatusCode = table.Column<int>(type: "int", nullable: true),
                MaxAttempts = table.Column<int>(type: "int", nullable: false),
                NextRetryDueUtc = table.Column<long>(type: "bigint", nullable: true),
                PayloadJson = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Status = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                SubscriptionId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                SubscriptionName = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4")
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsWebhookDeliveryAttempts", x => x.Id);
            })
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "NinlilDnsWebhookSubscriptions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                AuthCredentialsEncrypted = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                AuthMode = table.Column<string>(type: "varchar(32)", maxLength: 32, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Comments = table.Column<string>(type: "varchar(4096)", maxLength: 4096, nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false),
                EventTypeNames = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                HmacSigningSecretEncrypted = table.Column<string>(type: "longtext", nullable: true)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                IsDisabled = table.Column<bool>(type: "tinyint(1)", nullable: false),
                MaxDeliveryAttempts = table.Column<int>(type: "int", nullable: false),
                Name = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                OriginatingNodeId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                TargetUrl = table.Column<string>(type: "varchar(2048)", maxLength: 2048, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsWebhookSubscriptions", x => x.Id);
            })
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsWebhookAttempts_SubscriptionId_CreatedAtUtc_Id",
            table: "NinlilDnsWebhookDeliveryAttempts",
            columns: new[] { "SubscriptionId", "CreatedAtUtc", "Id" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsWebhookDeliveryAttempts_CompletedAtUtc",
            table: "NinlilDnsWebhookDeliveryAttempts",
            column: "CompletedAtUtc");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsWebhookDeliveryAttempts_Status_NextRetryDueUtc",
            table: "NinlilDnsWebhookDeliveryAttempts",
            columns: new[] { "Status", "NextRetryDueUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsWebhookSubscriptions_Name",
            table: "NinlilDnsWebhookSubscriptions",
            column: "Name",
            unique: true);

        migrationBuilder.Sql(
            """
            INSERT INTO `NinlilDnsWebhookSubscriptions` (`Id`, `Name`, `TargetUrl`, `EventTypeNames`, `AuthMode`, `AuthCredentialsEncrypted`, `HmacSigningSecretEncrypted`, `MaxDeliveryAttempts`, `IsDisabled`, `Comments`, `CreatedAtUtc`, `UpdatedAtUtc`, `OriginatingNodeId`)
            SELECT `Id`, `Name`, `TargetUrl`, `EventTypeNames`, COALESCE(`AuthMode`, 'None'), `AuthCredentialsEncrypted`, `HmacSigningSecretEncrypted`, `MaxDeliveryAttempts`, `IsDisabled`, `Comments`, `CreatedAtUtc`, `UpdatedAtUtc`, `OriginatingNodeId`
            FROM `NinlilDnsNotificationChannels`
            WHERE `Kind` = 'Webhook';
            """
        );

        migrationBuilder.Sql(
            """
            INSERT INTO `NinlilDnsWebhookDeliveryAttempts` (`Id`, `EventTypeName`, `Status`, `AttemptCount`, `MaxAttempts`, `CreatedAtUtc`, `LastAttemptedAtUtc`, `NextRetryDueUtc`, `LastHttpStatusCode`, `LastErrorMessage`, `CompletedAtUtc`, `SubscriptionId`, `SubscriptionName`, `PayloadJson`)
            SELECT `Id`, `EventTypeName`, `Status`, `AttemptCount`, `MaxAttempts`, `CreatedAtUtc`, `LastAttemptedAtUtc`, `NextRetryDueUtc`, `LastHttpStatusCode`, `LastErrorMessage`, `CompletedAtUtc`, `ChannelId`, `ChannelName`, `Payload`
            FROM `NinlilDnsNotificationDeliveries`
            WHERE `ChannelKind` = 'Webhook';
            """
        );
    }
}
