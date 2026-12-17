using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.EntityFrameworkCore;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>
///     Seeds query-log rows during upgrade tests when only the original log columns exist.
///     The current repository requires the current schema.
/// </summary>
internal static class LegacyQueryLogRow
{
    /// <summary>Adds a row without referencing any outcome columns.</summary>
    public static Task<int> InsertAsync(
        NinlilDnsContext context,
        StorageEngineEnum engine,
        DnsQueryLogEntryEntity entry
    )
    {
        string[] columns =
        [
            "Id",
            "CreatedAtUtc",
            "OccurredAtUtc",
            "ClientAddress",
            "ClientIdentifier",
            "Protocol",
            "QueriedName",
            "QueriedType",
            "ResponseCode",
            "AnswerCount",
        ];
        string table = Quote(engine, "NinlilDnsQueryLogEntries");
        string columnNames = string.Join(", ", columns.Select(name => Quote(engine, name)));
        string values = "{0}, {1}, {2}, {3}, {4}, {5}, {6}, {7}, {8}, {9}";
        string sql = $"INSERT INTO {table} ({columnNames}) VALUES ({values})";

        return context.Database.ExecuteSqlRawAsync(
            sql,
            entry.Id,
            entry.CreatedAtUtc,
            entry.OccurredAtUtc.UtcTicks,
            entry.ClientAddress,
            entry.ClientIdentifier,
            entry.Protocol.ToString(),
            entry.QueriedName,
            entry.QueriedType.ToString(),
            entry.ResponseCode.ToString(),
            entry.AnswerCount
        );
    }

    private static string Quote(StorageEngineEnum engine, string identifier) =>
        engine switch
        {
            StorageEngineEnum.MySql => $"`{identifier}`",
            StorageEngineEnum.SqlServer => $"[{identifier}]",
            _ => $"\"{identifier}\"",
        };
}
