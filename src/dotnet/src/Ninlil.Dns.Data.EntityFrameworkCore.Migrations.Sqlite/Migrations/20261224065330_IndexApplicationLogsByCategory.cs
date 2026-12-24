using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class IndexApplicationLogsByCategory : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The provider writes a clock, optional fractional digits and a signed offset.
        // Pass only whole seconds and the offset to SQLite's datetime parser. Reattach the
        // fractional ticks separately to avoid rounding at a second boundary.
        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsLogs"
            SET "TimestampUtc" =
                (unixepoch(substr("TimestampUtc", 1, 19) || substr("TimestampUtc", -6)) + 62135596800) * 10000000
                + CASE WHEN substr("TimestampUtc", 20, 1) = '.'
                    THEN CAST(substr(substr("TimestampUtc", 21, length("TimestampUtc") - 26) || '0000000', 1, 7) AS INTEGER)
                    ELSE 0 END;
            """
        );

        migrationBuilder.AlterColumn<long>(
            name: "TimestampUtc",
            table: "NinlilDnsLogs",
            type: "INTEGER",
            nullable: false,
            oldClrType: typeof(DateTimeOffset),
            oldType: "TEXT");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsLogs_Category_TimestampUtc_Id",
            table: "NinlilDnsLogs",
            columns: new[] { "Category", "TimestampUtc", "Id" },
            descending: new[] { false, true, true });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsLogs_Category_TimestampUtc_Id",
            table: "NinlilDnsLogs");

        // Produce provider-compatible UTC text without converting ticks through a float.
        migrationBuilder.Sql(
            """
            UPDATE "NinlilDnsLogs"
            SET "TimestampUtc" =
                strftime('%Y-%m-%d %H:%M:%S', "TimestampUtc" / 10000000 - 62135596800, 'unixepoch')
                || '.' || printf('%07d', "TimestampUtc" % 10000000) || '+00:00';
            """
        );

        migrationBuilder.AlterColumn<DateTimeOffset>(
            name: "TimestampUtc",
            table: "NinlilDnsLogs",
            type: "TEXT",
            nullable: false,
            oldClrType: typeof(long),
            oldType: "INTEGER");
    }
}
