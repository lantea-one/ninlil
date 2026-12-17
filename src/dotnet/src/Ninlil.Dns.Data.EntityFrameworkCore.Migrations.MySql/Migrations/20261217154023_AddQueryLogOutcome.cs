using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.MySql.Migrations;

/// <inheritdoc />
public partial class AddQueryLogOutcome : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AnswerSource",
            table: "NinlilDnsQueryLogEntries",
            type: "varchar(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "Server")
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<string>(
            name: "AnswerSummary",
            table: "NinlilDnsQueryLogEntries",
            type: "varchar(512)",
            maxLength: 512,
            nullable: true)
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<string>(
            name: "BlockKind",
            table: "NinlilDnsQueryLogEntries",
            type: "varchar(32)",
            maxLength: 32,
            nullable: true)
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<Guid>(
            name: "BlockListId",
            table: "NinlilDnsQueryLogEntries",
            type: "char(36)",
            nullable: true,
            collation: "ascii_general_ci");

        migrationBuilder.AddColumn<string>(
            name: "BlockListName",
            table: "NinlilDnsQueryLogEntries",
            type: "varchar(255)",
            maxLength: 255,
            nullable: true)
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<string>(
            name: "BlockRule",
            table: "NinlilDnsQueryLogEntries",
            type: "varchar(512)",
            maxLength: 512,
            nullable: true)
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<long>(
            name: "ElapsedMicroseconds",
            table: "NinlilDnsQueryLogEntries",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<bool>(
            name: "IsAuthenticData",
            table: "NinlilDnsQueryLogEntries",
            type: "tinyint(1)",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "Opcode",
            table: "NinlilDnsQueryLogEntries",
            type: "varchar(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "Query")
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.AddColumn<string>(
            name: "Upstream",
            table: "NinlilDnsQueryLogEntries",
            type: "varchar(255)",
            maxLength: 255,
            nullable: true)
            .Annotation("MySql:CharSet", "utf8mb4");

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsQueryLogEntries_AnswerSource_OccurredAtUtc",
            table: "NinlilDnsQueryLogEntries",
            columns: new[] { "AnswerSource", "OccurredAtUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_NinlilDnsQueryLogEntries_BlockListId_OccurredAtUtc",
            table: "NinlilDnsQueryLogEntries",
            columns: new[] { "BlockListId", "OccurredAtUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsQueryLogEntries_AnswerSource_OccurredAtUtc",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropIndex(
            name: "IX_NinlilDnsQueryLogEntries_BlockListId_OccurredAtUtc",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "AnswerSource",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "AnswerSummary",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "BlockKind",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "BlockListId",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "BlockListName",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "BlockRule",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "ElapsedMicroseconds",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "IsAuthenticData",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "Opcode",
            table: "NinlilDnsQueryLogEntries");

        migrationBuilder.DropColumn(
            name: "Upstream",
            table: "NinlilDnsQueryLogEntries");
    }
}
