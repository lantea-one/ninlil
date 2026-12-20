using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class AddStatisticsRollups : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsMetrics_Category_Name_TimestampUtc",
            table: "NinlilDnsMetrics");

        migrationBuilder.AlterColumn<string>(
            name: "Name",
            table: "NinlilDnsMetrics",
            type: "character varying(320)",
            maxLength: 320,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(256)",
            oldMaxLength: 256);

        migrationBuilder.AddColumn<int>(
            name: "BucketSeconds",
            table: "NinlilDnsMetrics",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "NodeId",
            table: "NinlilDnsMetrics",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        // Legacy samples have no natural rollup key and may share a timestamp.
        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsMetrics" SET "NodeId" = "Id" WHERE "BucketSeconds" = 0;
            """
        );

        migrationBuilder.CreateTable(
            name: "NinlilDnsQueryTopItems",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                NodeId = table.Column<Guid>(type: "uuid", nullable: false),
                BucketStartUtc = table.Column<long>(type: "bigint", nullable: false),
                Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                Key = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                Count = table.Column<long>(type: "bigint", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
            name: "IX_NinlilDnsMetrics_NodeId_Category_Name_BucketSeconds_Timesta~",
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
        migrationBuilder.DropTable(
            name: "NinlilDnsQueryTopItems");

        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsMetrics_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics");

        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsMetrics_Category_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics");

        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsMetrics_NodeId_Category_Name_BucketSeconds_Timesta~",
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

        migrationBuilder.AlterColumn<string>(
            name: "Name",
            table: "NinlilDnsMetrics",
            type: "character varying(256)",
            maxLength: 256,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(320)",
            oldMaxLength: 320);

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_Category_Name_TimestampUtc",
            table: "NinlilDnsMetrics",
            columns: new[] { "Category", "Name", "TimestampUtc" });
    }
}
