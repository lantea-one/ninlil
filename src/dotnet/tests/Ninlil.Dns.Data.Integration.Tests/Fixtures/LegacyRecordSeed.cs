using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.EntityFrameworkCore;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Fixtures;

/// <summary>
///     Seeds record rows in migration fixtures without relying on the current EF entity model.
/// </summary>
internal static class LegacyRecordSeed
{
    /// <summary>
    ///     Inserts an IN A record using the columns available on schemas without record aging.
    /// </summary>
    public static Task InsertAsync(
        NinlilDnsContext context,
        StorageEngineEnum engine,
        Guid zoneId,
        Guid recordId,
        string name,
        string dataJson,
        long timeToLiveSeconds = 0
    )
    {
        string Quote(string column) => LegacyZoneSeed.Quote(engine, column);
        string columns = string.Join(
            ", ",
            new[]
            {
                "Id",
                "ZoneId",
                "Name",
                "Type",
                "Class",
                "TimeToLiveSeconds",
                "DataJson",
                "CreatedAtUtc",
                "IsDisabled",
                "ExcludeFromSync",
            }.Select(Quote)
        );

        // Use only the columns present before the migration, so the test covers its upgrade path.
        string disabled = engine == StorageEngineEnum.PostgreSql ? "FALSE" : "0";
        string sql =
            $"INSERT INTO {Quote("NinlilDnsRecords")} ({columns}) "
            + $"VALUES ({{0}}, {{1}}, {{2}}, 'A', 'Internet', {{3}}, {{4}}, {{5}}, {disabled}, {disabled})";
        return context.Database.ExecuteSqlRawAsync(
            sql,
            recordId,
            zoneId,
            name,
            timeToLiveSeconds,
            dataJson,
            DateTime.UtcNow
        );
    }
}
