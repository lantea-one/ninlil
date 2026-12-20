using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.SqlServer.Migrations;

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
            type: "nvarchar(320)",
            maxLength: 320,
            nullable: false,
            collation: "Latin1_General_100_BIN2",
            oldClrType: typeof(string),
            oldType: "nvarchar(256)",
            oldMaxLength: 256);

        migrationBuilder.AlterColumn<string>(
            name: "Category",
            table: "NinlilDnsMetrics",
            type: "nvarchar(128)",
            maxLength: 128,
            nullable: false,
            collation: "Latin1_General_100_BIN2",
            oldClrType: typeof(string),
            oldType: "nvarchar(128)",
            oldMaxLength: 128);

        migrationBuilder.AddColumn<int>(
            name: "BucketSeconds",
            table: "NinlilDnsMetrics",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "NodeId",
            table: "NinlilDnsMetrics",
            type: "uniqueidentifier",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        // Legacy samples have no natural rollup key and may share a timestamp.
        migrationBuilder.Sql(
            """
            UPDATE [NinlilDnsMetrics] SET [NodeId] = [Id] WHERE [BucketSeconds] = 0;
            """
        );

        migrationBuilder.CreateTable(
            name: "NinlilDnsQueryTopItems",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                NodeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                BucketStartUtc = table.Column<long>(type: "bigint", nullable: false),
                Kind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                Key = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_BIN2"),
                Count = table.Column<long>(type: "bigint", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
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

        migrationBuilder.AlterColumn<string>(
            name: "Name",
            table: "NinlilDnsMetrics",
            type: "nvarchar(256)",
            maxLength: 256,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(320)",
            oldMaxLength: 320,
            oldCollation: "Latin1_General_100_BIN2");

        migrationBuilder.AlterColumn<string>(
            name: "Category",
            table: "NinlilDnsMetrics",
            type: "nvarchar(128)",
            maxLength: 128,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(128)",
            oldMaxLength: 128,
            oldCollation: "Latin1_General_100_BIN2");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_Category_Name_TimestampUtc",
            table: "NinlilDnsMetrics",
            columns: new[] { "Category", "Name", "TimestampUtc" });
    }
}
