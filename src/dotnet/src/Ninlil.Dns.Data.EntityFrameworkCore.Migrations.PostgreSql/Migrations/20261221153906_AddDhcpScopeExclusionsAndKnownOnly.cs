using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class AddDhcpScopeExclusionsAndKnownOnly : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ExcludedRanges",
            table: "NinlilDhcpScopes",
            type: "text",
            nullable: false,
            defaultValueSql: "('[]')");

        migrationBuilder.AddColumn<bool>(
            name: "KnownClientsOnly",
            table: "NinlilDhcpScopes",
            type: "boolean",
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
