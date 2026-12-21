using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.Sqlite.Migrations;

/// <inheritdoc />
public partial class AddDhcpScopeHostNameConflictPolicy : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "HostNameConflictPolicy",
            table: "NinlilDhcpScopes",
            type: "TEXT",
            maxLength: 32,
            nullable: false,
            defaultValue: "Refuse");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "HostNameConflictPolicy",
            table: "NinlilDhcpScopes");
    }
}
