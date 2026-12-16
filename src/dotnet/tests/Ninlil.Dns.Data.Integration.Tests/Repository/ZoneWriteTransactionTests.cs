using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Data.EngineHosts;
using Ninlil.Dns.Data.Integration.Tests.Fixtures;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Dns.Server.Authoritative.Options;
using Ninlil.Dns.Server.Authoritative.Templates;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Data.Integration.Tests.Repository;

/// <summary>
///     Exercises scoped zone writes through the configured engine using separate request scopes.
/// </summary>
public abstract class ZoneWriteTransactionTestsBase(EngineFixtureBase fixture)
{
    private const string Name = "host.example.test";

    /// <summary>Records and claims become visible together, and only a commit notifies caches.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAsync_ClaimAndRecord_OnlyPublishesCommittedWrites(bool commit)
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid zoneId = await AddZoneAsync(database);
        await using AsyncServiceScope writer = database.Services.CreateAsyncScope();
        List<Type> notified = [];
        using IDisposable subscription = database
            .Services.GetRequiredService<IEntityChangeNotifier>()
            .Subscribe([], types => notified.AddRange(types));
        await using (IUnitOfWorkTransaction transaction = await BeginAsync(writer, zoneId))
        {
            await AddClaimAsync(writer, zoneId);
            IRecordRepository records =
                writer.ServiceProvider.GetRequiredService<IRecordRepository>();
            await records.AddAsync(
                new RecordEntity
                {
                    Id = Guid.NewGuid(),
                    ZoneId = zoneId,
                    Name = Name,
                    Type = DnsResourceRecordTypeEnum.A,
                    TimeToLiveSeconds = 300,
                    DataJson = "{}",
                }
            );
            await SaveAsync(writer);
            Assert.Empty(notified);
            Assert.NotNull(await Owners(writer).GetAsync(zoneId, Name));
            Assert.Single(await records.ListByZoneIdAsync(zoneId));

            if (commit)
                await transaction.CommitAsync();
        }

        await using AsyncServiceScope reader = database.Services.CreateAsyncScope();
        IRecordRepository persisted =
            reader.ServiceProvider.GetRequiredService<IRecordRepository>();
        if (commit)
        {
            Assert.Contains(typeof(DnsNameOwnerEntity), notified);
            Assert.Contains(typeof(RecordEntity), notified);
            Assert.NotNull(await Owners(reader).GetAsync(zoneId, Name));
            Assert.Single(await persisted.ListByZoneIdAsync(zoneId));
        }
        else
        {
            Assert.Empty(notified);
            Assert.Null(await Owners(reader).GetAsync(zoneId, Name));
            Assert.Empty(await persisted.ListByZoneIdAsync(zoneId));
        }
    }

    /// <summary>A second protected writer waits for the first claim or receives a transaction conflict.</summary>
    [Fact]
    public async Task BeginAsync_CompetingScope_CannotReadAnObsoleteOwner()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        Guid zoneId = await AddZoneAsync(database);
        await using AsyncServiceScope writer = database.Services.CreateAsyncScope();
        await using AsyncServiceScope competing = database.Services.CreateAsyncScope();
        await using (IUnitOfWorkTransaction first = await BeginAsync(writer, zoneId))
        {
            await AddClaimAsync(writer, zoneId);
            await SaveAsync(writer);

            // SQLite may synchronously wait for its writer lock in BeginAsync.
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
            Task<IUnitOfWorkTransaction> waiting = Task.Run(() =>
                BeginAsync(competing, zoneId, timeout.Token)
            );
            try
            {
                if (await Task.WhenAny(waiting, Task.Delay(500)) == waiting)
                {
                    Exception failure = await Record.ExceptionAsync(async () =>
                    {
                        await using IUnitOfWorkTransaction early = await waiting;
                    });
                    // A Mongo write conflict aborts the transaction instead of waiting.
                    Assert.True(
                        fixture.Engine == StorageEngineEnum.MongoDb
                            && failure is MongoDB.Driver.MongoException,
                        $"A second writer acquired the zone before the first committed: {failure}."
                    );
                }
            }
            finally
            {
                await first.CommitAsync();
            }

            try
            {
                await using IUnitOfWorkTransaction next = await waiting.WaitAsync(timeout.Token);
                Assert.NotNull(await Owners(competing).GetAsync(zoneId, Name));
            }
            catch (MongoDB.Driver.MongoException exception)
                when (exception.HasErrorLabel("TransientTransactionError"))
            {
                // Start a new scope after a database rejects an overlapping transaction.
                await using AsyncServiceScope retry = database.Services.CreateAsyncScope();
                await using IUnitOfWorkTransaction second = await BeginAsync(retry, zoneId);
                Assert.NotNull(await Owners(retry).GetAsync(zoneId, Name));
            }
            // EF can wrap PostgreSQL's serialization failure in an InvalidOperationException.
            catch (Exception exception)
                when (exception.GetBaseException() is Npgsql.PostgresException { SqlState: "40001" }
                )
            {
                await using AsyncServiceScope retry = database.Services.CreateAsyncScope();
                await using IUnitOfWorkTransaction second = await BeginAsync(retry, zoneId);
                Assert.NotNull(await Owners(retry).GetAsync(zoneId, Name));
            }
        }
    }

    /// <summary>Interrupts creation after the save to prove both journals and zones share the transaction.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAsync_ActiveDirectoryTemplate_PublishesOnlyACommittedZonePair(
        bool interrupt
    )
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        TemplateEvents events = new();
        await using (AsyncServiceScope scope = database.Services.CreateAsyncScope())
        {
            IServiceProvider services = scope.ServiceProvider;
            IUnitOfWork work = services.GetRequiredService<IUnitOfWork>();
            ActiveDirectoryZoneTemplateService template = new(
                services.GetRequiredService<IZoneRepository>(),
                services.GetRequiredService<IRecordRepository>(),
                services.GetRequiredService<IZoneChangeJournalRepository>(),
                interrupt ? new InterruptedSave(work) : work,
                services.GetRequiredService<IZoneWriteTransactionFactory>(),
                new ZoneWriteSerializer(),
                events,
                Microsoft.Extensions.Options.Options.Create(
                    new AuthoritativeServerOptions { HostnameString = "ns.example.net" }
                ),
                TimeProvider.System
            );
            var request = template.CreateAsync(
                "corp.example",
                "CORP.EXAMPLE",
                [new("dc.corp.example", ["192.0.2.9"])],
                true
            );
            if (interrupt)
                await Assert.ThrowsAsync<OperationCanceledException>(() => request);
            else
                await request;
        }

        Assert.Equal(interrupt ? 0 : 2, events.Published);
        await using AsyncServiceScope read = database.Services.CreateAsyncScope();
        IZoneRepository zones = read.ServiceProvider.GetRequiredService<IZoneRepository>();
        IRecordRepository records = read.ServiceProvider.GetRequiredService<IRecordRepository>();
        IZoneChangeJournalRepository journals =
            read.ServiceProvider.GetRequiredService<IZoneChangeJournalRepository>();
        foreach (string name in new[] { "corp.example", "_msdcs.corp.example" })
        {
            ZoneEntity zone = await zones.FindByNameAsync(name);
            if (interrupt)
            {
                Assert.Null(zone);
                continue;
            }
            Assert.NotNull(zone);
            Assert.Single(await journals.ListSinceSerialAsync(zone.Id, 0));
            Assert.Contains(
                await records.ListByZoneIdAsync(zone.Id),
                record => record.Type == DnsResourceRecordTypeEnum.Srv
            );
        }
    }

    /// <summary>Simulates a cancellation after every write has reached storage but before commit.</summary>
    private sealed class InterruptedSave(IUnitOfWork work) : IUnitOfWork
    {
        /// <inheritdoc />
        public async Task<int> SaveChangesAsync(CancellationToken stoppingToken = default)
        {
            await work.SaveChangesAsync(stoppingToken);
            throw new OperationCanceledException();
        }
    }

    /// <summary>Counts the zone notifications available to the authoritative cache.</summary>
    private sealed class TemplateEvents : IDnsServerEventPublisher
    {
        /// <summary>Number of committed zone changes.</summary>
        public int Published { get; private set; }

        /// <inheritdoc />
        public void Publish(IDnsServerEvent domainEvent)
        {
            if (domainEvent is DnsZoneChangedEvent)
                Published++;
        }
    }

    private static async Task<Guid> AddZoneAsync(EngineDatabase database)
    {
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        ZoneEntity zone = new() { Id = Guid.NewGuid(), Name = "example.test" };
        await scope.ServiceProvider.GetRequiredService<IZoneRepository>().AddAsync(zone);
        await SaveAsync(scope);
        return zone.Id;
    }

    private static IDnsNameOwnerRepository Owners(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IDnsNameOwnerRepository>();

    private static Task AddClaimAsync(AsyncServiceScope scope, Guid zoneId) =>
        Owners(scope)
            .SetAsync(
                new DnsNameOwnerEntity
                {
                    Id = Guid.NewGuid(),
                    ZoneId = zoneId,
                    Name = Name,
                    Principal = "host@EXAMPLE.TEST",
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                }
            );

    private static Task SaveAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

    private static async Task<IUnitOfWorkTransaction> BeginAsync(
        AsyncServiceScope scope,
        Guid zoneId,
        CancellationToken stoppingToken = default
    )
    {
        IZoneWriteTransactionFactory factory =
            scope.ServiceProvider.GetService<IZoneWriteTransactionFactory>();
        Assert.NotNull(factory);
        IUnitOfWorkTransaction transaction = await factory.BeginAsync(zoneId, stoppingToken);
        Assert.NotNull(transaction);
        return transaction;
    }
}

/// <summary>Exercises the protected DNS write scope on SQLite.</summary>
[Collection(SqliteCollection.Name)]
public sealed class SqliteZoneWriteTransactionTests(SqliteEngineFixture fixture)
    : ZoneWriteTransactionTestsBase(fixture);

/// <summary>Exercises the protected DNS write scope on PostgreSQL.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class PostgreSqlZoneWriteTransactionTests(PostgreSqlEngineFixture fixture)
    : ZoneWriteTransactionTestsBase(fixture);

/// <summary>Exercises the protected DNS write scope on MySQL.</summary>
[Collection(MySqlCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MySqlZoneWriteTransactionTests(MySqlEngineFixture fixture)
    : ZoneWriteTransactionTestsBase(fixture);

/// <summary>Exercises the protected DNS write scope on SQL Server.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class SqlServerZoneWriteTransactionTests(SqlServerEngineFixture fixture)
    : ZoneWriteTransactionTestsBase(fixture);

/// <summary>Exercises the protected DNS write scope on a MongoDB replica set.</summary>
[Collection(MongoDbCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbZoneWriteTransactionTests(MongoDbEngineFixture fixture)
    : ZoneWriteTransactionTestsBase(fixture)
{
    /// <summary>Checks the database guard across independent writers with unrelated new zone IDs.</summary>
    [Fact]
    public async Task BeginCreationAsync_ConcurrentProvisioning_ConflictsUntilTheFirstRequestCommits()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        async Task<IUnitOfWorkTransaction> BeginCreationAsync(AsyncServiceScope scope) =>
            await scope
                .ServiceProvider.GetRequiredService<IZoneWriteTransactionFactory>()
                .BeginCreationAsync(Guid.NewGuid(), timeout.Token);

        // Establish the counter before testing two updates to the same document.
        await using (AsyncServiceScope setup = database.Services.CreateAsyncScope())
        await using (IUnitOfWorkTransaction initial = await BeginCreationAsync(setup))
            await initial.CommitAsync(timeout.Token);

        await using AsyncServiceScope writer = database.Services.CreateAsyncScope();
        await using AsyncServiceScope other = database.Services.CreateAsyncScope();
        await using IUnitOfWorkTransaction first = await BeginCreationAsync(writer);
        await Assert.ThrowsAsync<ConflictException>(async () =>
        {
            await using IUnitOfWorkTransaction second = await BeginCreationAsync(other);
        });
        await first.CommitAsync(timeout.Token);
        await using AsyncServiceScope retry = database.Services.CreateAsyncScope();
        await using IUnitOfWorkTransaction next = await BeginCreationAsync(retry);
        await next.CommitAsync(timeout.Token);
    }
}

/// <summary>Checks that standalone MongoDB declines a protected write before anything is staged.</summary>
[Collection(MongoDbStandaloneCollection.Name)]
[Trait("Category", "RequiresDocker")]
public sealed class MongoDbStandaloneZoneWriteTransactionTests(
    MongoDbStandaloneEngineFixture fixture
)
{
    /// <summary>Reports that the topology cannot commit an atomic zone write.</summary>
    [Fact]
    public async Task BeginAsync_StandaloneMongoDb_ReturnsNoTransaction()
    {
        await using EngineDatabase database = await fixture.CreateDatabaseAsync();
        await using AsyncServiceScope scope = database.Services.CreateAsyncScope();
        IZoneWriteTransactionFactory factory =
            scope.ServiceProvider.GetService<IZoneWriteTransactionFactory>();
        Assert.NotNull(factory);
        Assert.Null(await factory.BeginAsync(Guid.NewGuid()));
        Assert.Null(await factory.BeginCreationAsync(Guid.NewGuid()));
    }
}
