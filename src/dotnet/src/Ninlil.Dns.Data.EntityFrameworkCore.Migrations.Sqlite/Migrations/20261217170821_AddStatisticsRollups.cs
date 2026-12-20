using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class AddStatisticsRollups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsMetrics_Category_Name_TimestampUtc",
            table: "NinlilDnsMetrics");

        migrationBuilder.AddColumn<int>(
            name: "BucketSeconds",
            table: "NinlilDnsMetrics",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "NodeId",
            table: "NinlilDnsMetrics",
            type: "TEXT",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        // Legacy samples have no natural rollup key and may share a timestamp.
        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsMetrics" SET "NodeId" = "Id" WHERE "BucketSeconds" = 0;
            """
        );

        // Normalize the legacy offset while keeping the original fractional seconds.
        // SQLite date arithmetic rounds fractions, so apply it only to whole seconds.
        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsMetrics"
               SET "TimestampUtc" =
                   strftime('%Y-%m-%d %H:%M:%S', substr("TimestampUtc", 1, 19) || substr("TimestampUtc", -6))
                   || substr("TimestampUtc", 20, length("TimestampUtc") - 25)
             WHERE substr("TimestampUtc", -6, 1) IN ('+', '-');
            """
        );

        migrationBuilder.CreateTable(
            name: "NinlilDnsQueryTopItems",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "TEXT", nullable: false),
                NodeId = table.Column<Guid>(type: "TEXT", nullable: false),
                BucketStartUtc = table.Column<long>(type: "INTEGER", nullable: false),
                Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                Key = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                Count = table.Column<long>(type: "INTEGER", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsQueryTopItems", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics",
            columns: new[] { "BucketSeconds", "TimestampUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_Category_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics",
            columns: new[] { "Category", "BucketSeconds", "TimestampUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_NodeId_Category_Name_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics",
            columns: new[] { "NodeId", "Category", "Name", "BucketSeconds", "TimestampUtc" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_TimestampUtc",
            table: "NinlilDnsMetrics",
            column: "TimestampUtc");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsQueryTopItems_BucketStartUtc",
            table: "NinlilDnsQueryTopItems",
            column: "BucketStartUtc");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsQueryTopItems_Kind_BucketStartUtc",
            table: "NinlilDnsQueryTopItems",
            columns: new[] { "Kind", "BucketStartUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsQueryTopItems_NodeId_BucketStartUtc_Kind_Key",
            table: "NinlilDnsQueryTopItems",
            columns: new[] { "NodeId", "BucketStartUtc", "Kind", "Key" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The downgraded provider reads DateTimeOffset text with an explicit offset.
        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsMetrics"
               SET "TimestampUtc" = "TimestampUtc" || '+00:00'
             WHERE substr("TimestampUtc", -6, 1) NOT IN ('+', '-');
            """
        );

        migrationBuilder.DropTable(
            name: "NinlilDnsQueryTopItems");

        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsMetrics_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics");

        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsMetrics_Category_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics");

        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsMetrics_NodeId_Category_Name_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics");

        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsMetrics_TimestampUtc",
            table: "NinlilDnsMetrics");

        migrationBuilder.DropColumn(
            name: "BucketSeconds",
            table: "NinlilDnsMetrics");

        migrationBuilder.DropColumn(
            name: "NodeId",
            table: "NinlilDnsMetrics");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_Category_Name_TimestampUtc",
            table: "NinlilDnsMetrics",
            columns: new[] { "Category", "Name", "TimestampUtc" });
    }
}
