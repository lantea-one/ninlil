using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ninlil.Dns.Data.EntityFrameworkCore.Migrations.SqlServer.Migrations;

/// <inheritdoc />
public partial class AddQueryLogOutcome : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AnswerSource",
            table: "NinlilDnsQueryLogEntries",
            type: "nvarchar(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "Server");

        migrationBuilder.AddColumn<string>(
            name: "AnswerSummary",
            table: "NinlilDnsQueryLogEntries",
            type: "nvarchar(512)",
            maxLength: 512,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BlockKind",
            table: "NinlilDnsQueryLogEntries",
            type: "nvarchar(32)",
            maxLength: 32,
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "BlockListId",
            table: "NinlilDnsQueryLogEntries",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BlockListName",
            table: "NinlilDnsQueryLogEntries",
            type: "nvarchar(255)",
            maxLength: 255,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BlockRule",
            table: "NinlilDnsQueryLogEntries",
            type: "nvarchar(512)",
            maxLength: 512,
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "ElapsedMicroseconds",
            table: "NinlilDnsQueryLogEntries",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<bool>(
            name: "IsAuthenticData",
            table: "NinlilDnsQueryLogEntries",
            type: "bit",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "Opcode",
            table: "NinlilDnsQueryLogEntries",
            type: "nvarchar(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "Query");

        migrationBuilder.AddColumn<string>(
            name: "Upstream",
            table: "NinlilDnsQueryLogEntries",
            type: "nvarchar(255)",
            maxLength: 255,
            nullable: true);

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
