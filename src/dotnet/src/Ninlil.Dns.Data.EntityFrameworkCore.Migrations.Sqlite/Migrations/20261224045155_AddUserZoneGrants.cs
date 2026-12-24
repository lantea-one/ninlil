using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class AddUserZoneGrants : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AllowedZoneIds",
            table: "NinlilDnsUsers",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "ZoneGrantVersion",
            table: "NinlilDnsUsers",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0L);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AllowedZoneIds",
            table: "NinlilDnsUsers");

        migrationBuilder.DropColumn(
            name: "ZoneGrantVersion",
            table: "NinlilDnsUsers");
    }
}
