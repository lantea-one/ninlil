using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class AddSecureDynamicUpdate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "GssUpdateEnabled",
            table: "NinlilDnsZones",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "GssUpdatePrincipals",
            table: "NinlilDnsZones",
            type: "text",
            nullable: false,
            defaultValueSql: "('[]')");

        migrationBuilder.AddColumn<string>(
            name: "GssUpdateProxyPrincipals",
            table: "NinlilDnsZones",
            type: "text",
            nullable: false,
            defaultValueSql: "('[]')");

        migrationBuilder.AddColumn<string>(
            name: "UnsignedUpdateNetworks",
            table: "NinlilDnsZones",
            type: "text",
            nullable: false,
            defaultValueSql: "('[]')");

        migrationBuilder.CreateTable(
            name: "NinlilDnsNameOwners",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ZoneId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                Principal = table.Column<string>(type: "text", nullable: false),
                CreatedAtUtc = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NinlilDnsNameOwners", x => x.Id);
                table.ForeignKey(
                    name: "FK_NinlilDnsNameOwners_NinlilDnsZones_ZoneId",
                    column: x => x.ZoneId,
                    principalTable: "NinlilDnsZones",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsNameOwners_ZoneId_Name",
            table: "NinlilDnsNameOwners",
            columns: new[] { "ZoneId", "Name" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "NinlilDnsNameOwners");

        migrationBuilder.DropColumn(
            name: "GssUpdateEnabled",
            table: "NinlilDnsZones");

        migrationBuilder.DropColumn(
            name: "GssUpdatePrincipals",
            table: "NinlilDnsZones");

        migrationBuilder.DropColumn(
            name: "GssUpdateProxyPrincipals",
            table: "NinlilDnsZones");

        migrationBuilder.DropColumn(
            name: "UnsignedUpdateNetworks",
            table: "NinlilDnsZones");
    }
}
