using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.EntityFrameworkCore;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Fixtures;

/// <summary>
///     Inserts a zone into a migration fixture without depending on the current EF entity model.
/// </summary>
internal static class LegacyZoneSeed
{
    /// <summary>
    ///     Adds a primary zone with an optional TSIG update key. The insert uses the shared zone
    ///     columns and lets the schema supply the default for the cloud sync interval.
    /// </summary>
    public static Task InsertAsync(
        NinlilDnsContext context,
        StorageEngineEnum engine,
        Guid zoneId,
        string name,
        string updateTsigKey = null
    )
    {
        string columns = string.Join(
            ", ",
            new[]
            {
                "Id",
                "Name",
                "Type",
                "CreatedAtUtc",
                "IsDnssecSigned",
                "IsDisabled",
                "DynamicUpdateEnabled",
                "ValidateDnssec",
                "Nsec3Iterations",
                "DenialOfExistenceMode",
                "TransferTransport",
                "UpdateTsigKeyNames",
            }.Select(column => Quote(engine, column))
        );

        // PostgreSQL requires boolean literals here. Parameters keep the zone's values in the
        // native format of the provider.
        string disabled = engine == StorageEngineEnum.PostgreSql ? "FALSE" : "0";
        string enabled = engine == StorageEngineEnum.PostgreSql ? "TRUE" : "1";
        string dynamicUpdateEnabled = updateTsigKey is null ? disabled : enabled;
        string sql =
            $"INSERT INTO {Quote(engine, "NinlilDnsZones")} ({columns}) "
            + $"VALUES ({{0}}, {{1}}, 'Primary', {{2}}, {disabled}, {disabled}, "
            + $"{dynamicUpdateEnabled}, {disabled}, 0, 0, 0, {{3}})";
        return context.Database.ExecuteSqlRawAsync(
            sql,
            zoneId,
            name,
            new DateTime(2026, 10, 15, 8, 0, 0, DateTimeKind.Utc),
            updateTsigKey is null ? "[]" : JsonSerializer.Serialize(new[] { updateTsigKey })
        );
    }

    /// <summary>
    ///     Quotes a fixture's known table or column identifier for the selected engine.
    /// </summary>
    internal static string Quote(StorageEngineEnum engine, string identifier) =>
        engine switch
        {
            StorageEngineEnum.MySql => $"`{identifier}`",
            StorageEngineEnum.SqlServer => $"[{identifier}]",
            _ => $"\"{identifier}\"",
        };
}
