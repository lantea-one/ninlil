using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.MySql.Migrations;

/// <inheritdoc />
public partial class AddDhcpScopeExclusionsAndKnownOnly : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ExcludedRanges",
            table: "NinlilDhcpScopes",
            type: "longtext",
            nullable: false,
            defaultValueSql: "('[]')")
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<bool>(
            name: "KnownClientsOnly",
            table: "NinlilDhcpScopes",
            type: "tinyint(1)",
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
