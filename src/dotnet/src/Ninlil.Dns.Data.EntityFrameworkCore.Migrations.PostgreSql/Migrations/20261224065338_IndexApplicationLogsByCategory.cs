using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class IndexApplicationLogsByCategory : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsLogs_Category_TimestampUtc_Id",
            table: "NinlilDnsLogs",
            columns: new[] { "Category", "TimestampUtc", "Id" },
            descending: new[] { false, true, true });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsLogs_Category_TimestampUtc_Id",
            table: "NinlilDnsLogs");
    }
}
