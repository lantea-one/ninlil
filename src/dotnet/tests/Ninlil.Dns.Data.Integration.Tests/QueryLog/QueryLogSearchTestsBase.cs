using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.QueryLog;

/// <summary>
///     Exercises query-log search and count through each engine's repository using a fresh
///     database per test. Domain substring filters match literal punctuation and ignore case.
///     Outcome filters match the recorded source, block list, upstream label or operation.
/// </summary>
public abstract class QueryLogSearchTestsBase(EngineFixtureBase fixture) : IAsyncLifetime
{
    private static readonly Guid BlockList = Guid.NewGuid();

    private EngineDatabase _database;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _database = await fixture.CreateDatabaseAsync();

        // One name per special character, plus two decoys: "xdmarc..." is what an unescaped
        // underscore would also match, and "b.example" is what an unescaped "[b]" would match
        // on SQL Server (a character class).
        await using AsyncServiceScope scope = _database.Services.CreateAsyncScope();
        IDnsQueryLogRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnsQueryLogRepository>();
        IUnitOfWork unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        DateTimeOffset baseTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        string[] names =
        [
            "_dmarc.example.com",
            "xdmarc.example.com",
            "100%.example",
            "a[b].example",
            "b.example",
        ];

        for (int index = 0; index < names.Length; index++)
            await repository.AddAsync(
                new DnsQueryLogEntryEntity
                {
                    Id = Guid.NewGuid(),
                    CreatedAtUtc = baseTime.AddMinutes(index),
                    OccurredAtUtc = baseTime.AddMinutes(index),
                    ClientAddress = "203.0.113.10",
                    Protocol = DnsTransportProtocolEnum.Udp,
                    QueriedName = names[index],
                    QueriedType = DnsResourceRecordTypeEnum.A,
                    ResponseCode = DnsResponseCodeEnum.NoError,
                    AnswerCount = 1,
                    Opcode = index == 4 ? DnsOpcodeEnum.Update : DnsOpcodeEnum.Query,
                    AnswerSource = index switch
                    {
                        0 or 2 => DnsAnswerSourceEnum.Blocked,
                        1 or 3 => DnsAnswerSourceEnum.Forwarder,
                        _ => DnsAnswerSourceEnum.Authoritative,
                    },
                    BlockKind = index switch
                    {
                        0 => DnsBlockKindEnum.DomainList,
                        2 => DnsBlockKindEnum.Schedule,
                        _ => null,
                    },
                    BlockListId = index == 0 ? BlockList : null,
                    BlockListName = index == 0 ? "Ads" : null,
                    BlockRule = index == 0 ? "_dmarc.example.com" : null,
                    Upstream = index switch
                    {
                        1 => "Office 🌐",
                        3 => "office 🌐",
                        _ => null,
                    },
                    ElapsedMicroseconds = 4_000_000_000,
                    IsAuthenticData = index == 1,
                    AnswerSummary = index == 1 ? "xdmarc.example.com. 60 IN A 203.0.113.10" : null,
                }
            );

        await unitOfWork.SaveChangesAsync();
    }

    /// <inheritdoc />
    public Task DisposeAsync() => _database.DisposeAsync().AsTask();

    private async Task<(IReadOnlyList<string> Names, int Count)> SearchAsync(string term)
    {
        await using AsyncServiceScope scope = _database.Services.CreateAsyncScope();
        IDnsQueryLogRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnsQueryLogRepository>();
        DnsQueryLogSearchCriteria criteria = new(DomainContains: term);

        IReadOnlyList<DnsQueryLogEntryEntity> results = await repository.SearchAsync(
            criteria,
            skip: 0,
            take: 50
        );

        return (
            results.Select(entry => entry.QueriedName).ToList(),
            await repository.CountAsync(criteria)
        );
    }

    /// <summary>
    ///     The search and count match the literal underscore in the DMARC name only.
    /// </summary>
    [Fact]
    public async Task SearchAsync_TermWithUnderscore_MatchesTheUnderscoreLiterally()
    {
        (IReadOnlyList<string> names, int count) = await SearchAsync("_dmarc");

        Assert.Equal(["_dmarc.example.com"], names);
        Assert.Equal(1, count);
    }

    /// <summary>
    ///     A percent sign in the search term selects the entry containing that character.
    /// </summary>
    [Fact]
    public async Task SearchAsync_TermWithPercent_MatchesThePercentLiterally()
    {
        (IReadOnlyList<string> names, int count) = await SearchAsync("%");

        Assert.Equal(["100%.example"], names);
        Assert.Equal(1, count);
    }

    /// <summary>
    ///     Square brackets in a search term match the brackets in the stored domain.
    /// </summary>
    [Fact]
    public async Task SearchAsync_TermWithBrackets_MatchesTheBracketsLiterally()
    {
        (IReadOnlyList<string> names, int count) = await SearchAsync("[b]");

        Assert.Equal(["a[b].example"], names);
        Assert.Equal(1, count);
    }

    /// <summary>
    ///     The DMARC term selects the same entry and count when its case changes.
    /// </summary>
    [Fact]
    public async Task SearchAsync_TermInOtherCase_StillMatches()
    {
        (IReadOnlyList<string> names, int count) = await SearchAsync("_DMARC");

        Assert.Equal(["_dmarc.example.com"], names);
        Assert.Equal(1, count);
    }

    /// <summary>A blocked page includes schedule denials even when they have no block list.</summary>
    [Fact]
    public Task SearchAsync_BlockedOnly_ReturnsOnlyBlockedEntries() =>
        AssertOutcomeMatchesAsync(new(BlockedOnly: true), "100%.example", "_dmarc.example.com");

    /// <summary>An explicit false condition excludes blocked entries.</summary>
    [Fact]
    public Task SearchAsync_ExcludeBlocked_ReturnsOnlyUnblockedEntries() =>
        AssertOutcomeMatchesAsync(
            new(BlockedOnly: false),
            "b.example",
            "a[b].example",
            "xdmarc.example.com"
        );

    /// <summary>A dynamic update is distinct from a standard query with the same record type.</summary>
    [Fact]
    public Task SearchAsync_UpdateOpcode_ReturnsOnlyDynamicUpdates() =>
        AssertOutcomeMatchesAsync(new(Opcode: DnsOpcodeEnum.Update), "b.example");

    /// <summary>The outcome filters can be combined with the existing domain filter.</summary>
    [Fact]
    public Task SearchAsync_SourceAndDomain_ReturnsOnlyEntriesMatchingBothFilters() =>
        AssertOutcomeMatchesAsync(
            new(AnswerSource: DnsAnswerSourceEnum.Forwarder, DomainContains: "dmarc"),
            "xdmarc.example.com"
        );

    /// <summary>A list-specific search excludes denials with no list and retains the rule details.</summary>
    [Fact]
    public async Task SearchAsync_BlockListId_ReturnsOnlyTheMatchingList()
    {
        DnsQueryLogEntryEntity row = Assert.Single(
            await AssertOutcomeMatchesAsync(new(BlockListId: BlockList), "_dmarc.example.com")
        );
        Assert.Equal(DnsBlockKindEnum.DomainList, row.BlockKind);
        Assert.Equal(BlockList, row.BlockListId);
        Assert.Equal("Ads", row.BlockListName);
        Assert.Equal("_dmarc.example.com", row.BlockRule);
    }

    /// <summary>The configured upstream's spelling is significant even on case-insensitive databases.</summary>
    [Fact]
    public async Task SearchAsync_Upstream_ReturnsOnlyTheExactLabel()
    {
        DnsQueryLogEntryEntity row = Assert.Single(
            await AssertOutcomeMatchesAsync(new(Upstream: "Office 🌐"), "xdmarc.example.com")
        );
        Assert.Equal("Office 🌐", row.Upstream);
        Assert.Equal(4_000_000_000, row.ElapsedMicroseconds);
        Assert.True(row.IsAuthenticData);
        Assert.Equal("xdmarc.example.com. 60 IN A 203.0.113.10", row.AnswerSummary);
        await AssertOutcomeMatchesAsync(new(Upstream: "Office 🌐 "));
    }

    private async Task<IReadOnlyList<DnsQueryLogEntryEntity>> AssertOutcomeMatchesAsync(
        DnsQueryLogSearchCriteria criteria,
        params string[] names
    )
    {
        await using AsyncServiceScope scope = _database.Services.CreateAsyncScope();
        IDnsQueryLogRepository repository =
            scope.ServiceProvider.GetRequiredService<IDnsQueryLogRepository>();
        IReadOnlyList<DnsQueryLogEntryEntity> rows = await repository.SearchAsync(criteria, 0, 50);
        Assert.Equal(names, rows.Select(row => row.QueriedName));
        Assert.Equal(names.Length, await repository.CountAsync(criteria));
        return rows;
    }
}
