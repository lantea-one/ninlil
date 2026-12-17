using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EntityFrameworkCore;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Migrations;

/// <summary>
///     Tests that each relational engine can upgrade a database containing query-log rows.
///     The test exercises the actual migration and reads the preserved row through the repository.
/// </summary>
public abstract class QueryLogOutcomeMigrationTestsBase(EngineFixtureBase fixture)
{
    /// <summary>The new outcome fields have compatible defaults for already stored rows.</summary>
    [Fact]
    public async Task Migrate_WithLegacyQueryLogRow_PreservesTheRowAndSuppliesDefaults()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync(
            createSchema: false
        );
        NinlilDnsContext context = database.CreateContext();
        List<string> migrations = [.. context.Database.GetMigrations()];
        int outcomeIndex = migrations.FindIndex(id =>
            id.EndsWith("_AddQueryLogOutcome", StringComparison.Ordinal)
        );
        Assert.True(outcomeIndex > 0, "The outcome migration must have a preceding schema.");

        IMigrator migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(migrations[outcomeIndex - 1]);

        Guid id = Guid.NewGuid();
        DateTimeOffset now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        await LegacyQueryLogRow.InsertAsync(
            context,
            fixture.Engine,
            new DnsQueryLogEntryEntity
            {
                Id = id,
                CreatedAtUtc = now,
                OccurredAtUtc = now,
                ClientAddress = "192.0.2.1",
                ClientIdentifier = "00:11:22:33:44:55",
                Protocol = DnsTransportProtocolEnum.Udp,
                QueriedName = "legacy.example",
                QueriedType = DnsResourceRecordTypeEnum.A,
                ResponseCode = DnsResponseCodeEnum.NoError,
                AnswerCount = 1,
            }
        );

        await context.Database.MigrateAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IDnsQueryLogRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnsQueryLogRepository>();

        DnsQueryLogSearchCriteria criteria = new(
            AnswerSource: DnsAnswerSourceEnum.Server,
            BlockedOnly: false,
            Opcode: DnsOpcodeEnum.Query
        );

        DnsQueryLogEntryEntity entry = Assert.Single(await repository.SearchAsync(criteria, 0, 10));
        Assert.Equal(1, await repository.CountAsync(criteria));
        Assert.Equal(id, entry.Id);
        Assert.Equal(now, entry.OccurredAtUtc);
        Assert.Equal("legacy.example", entry.QueriedName);
        Assert.Equal(DnsOpcodeEnum.Query, entry.Opcode);
        Assert.Equal(DnsAnswerSourceEnum.Server, entry.AnswerSource);
        Assert.Equal(0, entry.ElapsedMicroseconds);
        Assert.False(entry.IsAuthenticData);
        Assert.Null(entry.Upstream);
        Assert.Null(entry.BlockKind);
        Assert.Null(entry.BlockListId);
        Assert.Null(entry.BlockListName);
        Assert.Null(entry.BlockRule);
        Assert.Null(entry.AnswerSummary);
    }
}
