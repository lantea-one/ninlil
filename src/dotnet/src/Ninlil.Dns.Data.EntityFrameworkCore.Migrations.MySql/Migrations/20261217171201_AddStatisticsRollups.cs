using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.MySql.Migrations;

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
            type: "varchar(320)",
            maxLength: 320,
            nullable: false,
            collation: "utf8mb4_bin",
            oldClrType: typeof(string),
            oldType: "varchar(256)",
            oldMaxLength: 256)
            .Annotation("MySql:CharSet", "utf8mb4")
            .OldAnnotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AlterColumn<string>(
            name: "Category",
            table: "NinlilDnsMetrics",
            type: "varchar(128)",
            maxLength: 128,
            nullable: false,
            collation: "utf8mb4_bin",
            oldClrType: typeof(string),
            oldType: "varchar(128)",
            oldMaxLength: 128)
            .Annotation("MySql:CharSet", "utf8mb4")
            .OldAnnotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<int>(
            name: "BucketSeconds",
            table: "NinlilDnsMetrics",
            type: "int",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "NodeId",
            table: "NinlilDnsMetrics",
            type: "char(36)",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            collation: "ascii_general_ci");

        // Legacy samples have no natural rollup key and may share a timestamp.
        migrationBuilder.Sql(
            """
            UPDATE `NinlilDnsMetrics` SET `NodeId` = `Id` WHERE `BucketSeconds` = 0;
            """
        );

        migrationBuilder.CreateTable(
            name: "NinlilDnsQueryTopItems",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                NodeId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                BucketStartUtc = table.Column<long>(type: "bigint", nullable: false),
                Kind = table.Column<string>(type: "varchar(16)", maxLength: 16, nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Key = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Count = table.Column<long>(type: "bigint", nullable: false),
                CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsQueryTopItems", x => x.Id);
            })
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics",
            columns: new[] { "BucketSeconds", "TimestampUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_Category_BucketSeconds_TimestampUtc",
            table: "NinlilDnsMetrics",
            columns: new[] { "Category", "BucketSeconds", "TimestampUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_NodeId_Category_Name_BucketSeconds_Timestam~",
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
            name: "IX_NinlilDnsMetrics_NodeId_Category_Name_BucketSeconds_Timestam~",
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
            type: "varchar(256)",
            maxLength: 256,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "varchar(320)",
            oldMaxLength: 320,
            oldCollation: "utf8mb4_bin")
            .Annotation("MySql:CharSet", "utf8mb4")
            .OldAnnotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AlterColumn<string>(
            name: "Category",
            table: "NinlilDnsMetrics",
            type: "varchar(128)",
            maxLength: 128,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "varchar(128)",
            oldMaxLength: 128,
            oldCollation: "utf8mb4_bin")
            .Annotation("MySql:CharSet", "utf8mb4")
            .OldAnnotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsMetrics_Category_Name_TimestampUtc",
            table: "NinlilDnsMetrics",
            columns: new[] { "Category", "Name", "TimestampUtc" });
    }
}
