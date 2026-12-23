using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.MySql.Migrations;

/// <inheritdoc />
public partial class AddForwarderScope : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ClientGroupId",
            table: "NinlilDnsForwarders",
            type: "char(36)",
            nullable: true,
            collation: "ascii_general_ci");

        migrationBuilder.AddColumn<Guid>(
            name: "ClientId",
            table: "NinlilDnsForwarders",
            type: "char(36)",
            nullable: true,
            collation: "ascii_general_ci");

        migrationBuilder.AddCheckConstraint(
            name: "CK_NinlilDnsForwarders_Scope",
            table: "NinlilDnsForwarders",
            sql: "`ClientId` IS NULL OR `ClientGroupId` IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "CK_NinlilDnsForwarders_Scope",
            table: "NinlilDnsForwarders");

        migrationBuilder.DropColumn(
            name: "ClientGroupId",
            table: "NinlilDnsForwarders");

        migrationBuilder.DropColumn(
            name: "ClientId",
            table: "NinlilDnsForwarders");
    }
}
