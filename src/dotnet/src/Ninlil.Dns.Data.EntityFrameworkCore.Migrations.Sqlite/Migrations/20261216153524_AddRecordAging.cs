using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class AddRecordAging : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "AgingEnabled",
            table: "NinlilDnsZones",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<long>(
            name: "AgingNoRefreshInterval",
            table: "NinlilDnsZones",
            type: "INTEGER",
            nullable: false,
            defaultValue: 6048000000000L);

        migrationBuilder.AddColumn<long>(
            name: "AgingRefreshInterval",
            table: "NinlilDnsZones",
            type: "INTEGER",
            nullable: false,
            defaultValue: 6048000000000L);

        migrationBuilder.AddColumn<long>(
            name: "DynamicRefreshedUtc",
            table: "NinlilDnsRecords",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsRecords_ZoneId_DynamicRefreshedUtc",
            table: "NinlilDnsRecords",
            columns: new[] { "ZoneId", "DynamicRefreshedUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsRecords_ZoneId_DynamicRefreshedUtc",
            table: "NinlilDnsRecords");

        migrationBuilder.DropColumn(
            name: "AgingEnabled",
            table: "NinlilDnsZones");

        migrationBuilder.DropColumn(
            name: "AgingNoRefreshInterval",
            table: "NinlilDnsZones");

        migrationBuilder.DropColumn(
            name: "AgingRefreshInterval",
            table: "NinlilDnsZones");

        migrationBuilder.DropColumn(
            name: "DynamicRefreshedUtc",
            table: "NinlilDnsRecords");
    }
}
