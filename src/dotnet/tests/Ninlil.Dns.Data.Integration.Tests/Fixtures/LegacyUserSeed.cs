using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.EntityFrameworkCore;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Fixtures;

/// <summary>Inserts a user into a migration fixture without depending on the current EF model.</summary>
internal static class LegacyUserSeed
{
    /// <summary>Writes the common required user columns, before the schema has zone grants.</summary>
    internal static Task InsertAsync(
        NinlilDnsContext context,
        StorageEngineEnum engine,
        Guid id,
        string userName,
        DateTimeOffset createdAtUtc
    )
    {
        string Quote(string identifier) => LegacyZoneSeed.Quote(engine, identifier);
        string columns = string.Join(
            ", ",
            new[]
            {
                "Id",
                "UserName",
                "NormalizedUserName",
                "EmailConfirmed",
                "PhoneNumberConfirmed",
                "TwoFactorEnabled",
                "LockoutEnabled",
                "AccessFailedCount",
                "IsDisabled",
                "CreatedAtUtc",
            }.Select(Quote)
        );
        string sql =
            $"INSERT INTO {Quote("NinlilDnsUsers")} ({columns}) "
            + "VALUES ({0}, {1}, {2}, {3}, {3}, {3}, {3}, 0, {3}, {4})";
        return context.Database.ExecuteSqlRawAsync(
            sql,
            id,
            userName,
            userName.ToUpperInvariant(),
            false,
            createdAtUtc
        );
    }
}
