using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.PostgreSql.Migrations;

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
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                AttemptCount = table.Column<int>(type: "integer", nullable: false),
                CompletedAtUtc = table.Column<long>(type: "bigint", nullable: true),
                CreatedAtUtc = table.Column<long>(type: "bigint", nullable: false),
                EventTypeName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                LastAttemptedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastErrorMessage = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                LastHttpStatusCode = table.Column<int>(type: "integer", nullable: true),
                MaxAttempts = table.Column<int>(type: "integer", nullable: false),
                NextRetryDueUtc = table.Column<long>(type: "bigint", nullable: true),
                PayloadJson = table.Column<string>(type: "text", nullable: true),
                Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                SubscriptionId = table.Column<Guid>(type: "uuid", nullable: false),
                SubscriptionName = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsWebhookDeliveryAttempts", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "NinlilDnsWebhookSubscriptions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                AuthCredentialsEncrypted = table.Column<string>(type: "text", nullable: true),
                AuthMode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                Comments = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: true),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                EventTypeNames = table.Column<string>(type: "text", nullable: true),
                HmacSigningSecretEncrypted = table.Column<string>(type: "text", nullable: true),
                IsDisabled = table.Column<bool>(type: "boolean", nullable: false),
                MaxDeliveryAttempts = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                OriginatingNodeId = table.Column<Guid>(type: "uuid", nullable: true),
                TargetUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                UpdatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsWebhookSubscriptions", x => x.Id);
            });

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
            INSERT INTO "NinlilDnsWebhookSubscriptions" ("Id", "Name", "TargetUrl", "EventTypeNames", "AuthMode", "AuthCredentialsEncrypted", "HmacSigningSecretEncrypted", "MaxDeliveryAttempts", "IsDisabled", "Comments", "CreatedAtUtc", "UpdatedAtUtc", "OriginatingNodeId")
            SELECT "Id", "Name", "TargetUrl", "EventTypeNames", COALESCE("AuthMode", 'None'), "AuthCredentialsEncrypted", "HmacSigningSecretEncrypted", "MaxDeliveryAttempts", "IsDisabled", "Comments", "CreatedAtUtc", "UpdatedAtUtc", "OriginatingNodeId"
            FROM "NinlilDnsNotificationChannels"
            WHERE "Kind" = 'Webhook';
            """
        );

        migrationBuilder.Sql(
            """
            INSERT INTO "NinlilDnsWebhookDeliveryAttempts" ("Id", "EventTypeName", "Status", "AttemptCount", "MaxAttempts", "CreatedAtUtc", "LastAttemptedAtUtc", "NextRetryDueUtc", "LastHttpStatusCode", "LastErrorMessage", "CompletedAtUtc", "SubscriptionId", "SubscriptionName", "PayloadJson")
            SELECT "Id", "EventTypeName", "Status", "AttemptCount", "MaxAttempts", "CreatedAtUtc", "LastAttemptedAtUtc", "NextRetryDueUtc", "LastHttpStatusCode", "LastErrorMessage", "CompletedAtUtc", "ChannelId", "ChannelName", "Payload"
            FROM "NinlilDnsNotificationDeliveries"
            WHERE "ChannelKind" = 'Webhook';
            """
        );
    }
}
