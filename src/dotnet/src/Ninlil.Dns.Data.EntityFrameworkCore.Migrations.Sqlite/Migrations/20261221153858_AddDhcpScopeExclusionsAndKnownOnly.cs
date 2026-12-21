using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class AddDhcpScopeExclusionsAndKnownOnly : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ExcludedRanges",
            table: "NinlilDhcpScopes",
            type: "TEXT",
            nullable: false,
            defaultValueSql: "('[]')");

        migrationBuilder.AddColumn<bool>(
            name: "KnownClientsOnly",
            table: "NinlilDhcpScopes",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ExcludedRanges",
            table: "NinlilDhcpScopes");

        migrationBuilder.DropColumn(
            name: "KnownClientsOnly",
            table: "NinlilDhcpScopes");
    }
}
