using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.MySql.Migrations;

/// <inheritdoc />
public partial class AddSecureDynamicUpdate : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "GssUpdateEnabled",
            table: "NinlilDnsZones",
            type: "tinyint(1)",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "GssUpdatePrincipals",
            table: "NinlilDnsZones",
            type: "longtext",
            nullable: false,
            defaultValueSql: "('[]')")
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<string>(
            name: "GssUpdateProxyPrincipals",
            table: "NinlilDnsZones",
            type: "longtext",
            nullable: false,
            defaultValueSql: "('[]')")
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<string>(
            name: "UnsignedUpdateNetworks",
            table: "NinlilDnsZones",
            type: "longtext",
            nullable: false,
            defaultValueSql: "('[]')")
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateTable(
            name: "NinlilDnsNameOwners",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                ZoneId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                Name = table.Column<string>(type: "varchar(255)", maxLength: 255, nullable: false, collation: "utf8mb4_bin")
                    .Annotation("MySql:CharSet", "utf8mb4"),
                Principal = table.Column<string>(type: "longtext", nullable: false)
                    .Annotation("MySql:CharSet", "utf8mb4"),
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
            })
            .Annotation("MySql:CharSet", "utf8mb4");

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
