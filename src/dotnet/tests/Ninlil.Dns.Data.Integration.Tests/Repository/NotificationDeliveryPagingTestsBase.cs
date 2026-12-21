using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>
///     This class holds the tests of the database-side delivery-attempt page
///     (<see cref="INotificationDeliveryRepository.SearchByChannelIdAsync" /> and
///     <see cref="INotificationDeliveryRepository.CountByChannelIdAsync" />) that run
///     against every engine: one subclass per engine supplies the fixture and a fresh database.
/// </summary>
public abstract class NotificationDeliveryPagingTestsBase(EngineFixtureBase fixture)
{
    private const int Count = 25;

    private static readonly DateTimeOffset Start = new(2026, 10, 9, 8, 0, 0, TimeSpan.Zero);

    private static NotificationDeliveryEntity Attempt(Guid channelId, DateTimeOffset at) =>
        new()
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = at,
            ChannelId = channelId,
            ChannelName = "sub",
            EventTypeName = "ZoneCreated",
            Payload = "{}",
            Status = NotificationDeliveryStatusEnum.Succeeded,
            AttemptCount = 1,
            MaxAttempts = 3,
        };

    /// <summary>
    ///     The pages come back newest first, are disjoint, cover every attempt of the
    ///     channel once, and the count ignores other channels.
    /// </summary>
    [Fact]
    public async Task SearchByChannelIdAsync_PagesNewestFirst_AndCountMatches()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid channelId = Guid.NewGuid();
        Guid otherId = Guid.NewGuid();

        // Two attempts share a timestamp so the Id tie-break is exercised.
        List<DateTimeOffset> times =
        [
            .. Enumerable.Range(0, Count - 1).Select(index => Start.AddSeconds(index * 7)),
            Start.AddSeconds(7),
        ];
        // Insert out of time order so the sort, not insertion order, decides.
        List<NotificationDeliveryEntity> mine =
        [
            .. times.OrderBy(_ => Guid.NewGuid()).Select(time => Attempt(channelId, time)),
        ];

        await using (AsyncServiceScope scope = database.Services.CreateAsyncScope())
        {
            INotificationDeliveryRepository repository =
                scope.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();
            foreach (NotificationDeliveryEntity attempt in mine)
                await repository.AddAsync(attempt);
            await repository.AddAsync(Attempt(otherId, Start.AddDays(1)));
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await using AsyncServiceScope check = database.Services.CreateAsyncScope();
        INotificationDeliveryRepository reader =
            check.ServiceProvider.GetRequiredService<INotificationDeliveryRepository>();

        Assert.Equal(Count, await reader.CountByChannelIdAsync(channelId));
        Assert.Equal(1, await reader.CountByChannelIdAsync(otherId));
        Assert.Equal(0, await reader.CountByChannelIdAsync(Guid.NewGuid()));

        List<NotificationDeliveryEntity> all = [];
        for (int skip = 0; skip < Count; skip += 10)
        {
            IReadOnlyList<NotificationDeliveryEntity> page = await reader.SearchByChannelIdAsync(
                channelId,
                skip,
                10
            );
            Assert.Equal(Math.Min(10, Count - skip), page.Count);
            all.AddRange(page);
        }

        Assert.Empty(await reader.SearchByChannelIdAsync(channelId, Count, 10));
        Assert.Equal(Count, all.Select(attempt => attempt.Id).Distinct().Count());
        Assert.All(all, attempt => Assert.Equal(channelId, attempt.ChannelId));

        // CreatedAtUtc descending, times read back equal to the millisecond. The Id tie-break
        // is deterministic but follows each engine's own Guid ordering (SQL Server sorts
        // uniqueidentifier differently from .NET), so only the distinct-rows check above
        // covers the tied pair.
        Assert.Equal(
            mine.Select(attempt => attempt.CreatedAtUtc).Order().Reverse(),
            all.Select(attempt => attempt.CreatedAtUtc)
        );
    }
}

/// <summary>This class runs <see cref="NotificationDeliveryPagingTestsBase" /> on SQLite (no Docker).</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteNotificationDeliveryPagingTests(SqliteEngineFixture fixture)
    : NotificationDeliveryPagingTestsBase(fixture);

/// <summary>This class runs <see cref="NotificationDeliveryPagingTestsBase" /> on PostgreSQL (Docker).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlNotificationDeliveryPagingTests(PostgreSqlEngineFixture fixture)
    : NotificationDeliveryPagingTestsBase(fixture);

/// <summary>This class runs <see cref="NotificationDeliveryPagingTestsBase" /> on MySQL (Docker).</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlNotificationDeliveryPagingTests(MySqlEngineFixture fixture)
    : NotificationDeliveryPagingTestsBase(fixture);

/// <summary>This class runs <see cref="NotificationDeliveryPagingTestsBase" /> on SQL Server (Docker).</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerNotificationDeliveryPagingTests(SqlServerEngineFixture fixture)
    : NotificationDeliveryPagingTestsBase(fixture);

/// <summary>
///     This class runs <see cref="NotificationDeliveryPagingTestsBase" /> on a MongoDB replica set (Docker).
/// </summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbNotificationDeliveryPagingTests(MongoDbEngineFixture fixture)
    : NotificationDeliveryPagingTestsBase(fixture);

/// <summary>
///     This class runs <see cref="NotificationDeliveryPagingTestsBase" /> on a standalone MongoDB (Docker).
/// </summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneNotificationDeliveryPagingTests(
    MongoDbStandaloneEngineFixture fixture
) : NotificationDeliveryPagingTestsBase(fixture);
