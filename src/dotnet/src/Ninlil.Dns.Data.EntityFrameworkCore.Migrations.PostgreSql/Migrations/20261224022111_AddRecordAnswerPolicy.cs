using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.PostgreSql.Migrations;

/// <inheritdoc />
public partial class AddRecordAnswerPolicy : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ClientGroupId",
            table: "NinlilDnsRecords",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "FailoverPriority",
            table: "NinlilDnsRecords",
            type: "integer",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ClientGroupId",
            table: "NinlilDnsRecords");

        migrationBuilder.DropColumn(
            name: "FailoverPriority",
            table: "NinlilDnsRecords");
    }
}
