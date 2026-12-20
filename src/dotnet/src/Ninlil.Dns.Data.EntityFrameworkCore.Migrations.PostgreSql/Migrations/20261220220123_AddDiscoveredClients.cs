using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class AddDiscoveredClients : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsAcknowledged",
            table: "NinlilDnsClients",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        // Preserve all devices already known to the operator as acknowledged.
        migrationBuilder.Sql(
            "UPDATE \"NinlilDnsClients\" SET \"IsAcknowledged\" = TRUE;"
        );

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsClients_Origin_IsAcknowledged",
            table: "NinlilDnsClients",
            columns: new[] { "Origin", "IsAcknowledged" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Preserve device rows on an explicit downgrade. Older builds recognize Manual.
        migrationBuilder.Sql(
            "UPDATE \"NinlilDnsClients\" SET \"Origin\" = 'Manual' WHERE \"Origin\" = 'Discovered';"
        );

        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsClients_Origin_IsAcknowledged",
            table: "NinlilDnsClients");

        migrationBuilder.DropColumn(
            name: "IsAcknowledged",
            table: "NinlilDnsClients");
    }
}
