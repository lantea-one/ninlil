using System.Linq.Expressions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.ClientSchedule.Tests;

/// <summary>
///     This class is an in-memory <see cref="IDnsClientRepository" /> for the engine tests. Client
///     identifiers are matched through <see cref="Addresses" />.
/// </summary>
public sealed class InMemoryDnsClientRepository : IDnsClientRepository
{
    /// <summary>
    ///     Stores the client records that the fixture links to identifiers through <see cref="Addresses" />.
    /// </summary>
    public readonly List<DnsClientEntity> Items = [];

    /// <summary>
    ///     This field stands in for the <c>DnsClientAddressEntity</c> table that the production
    ///     <see cref="GetByClientIdentifierAsync" /> joins through. The fixture's <c>AddClient</c>
    ///     helper fills it next to adding the <see cref="DnsClientEntity" /> to <see cref="Items" />.
    /// </summary>
    public readonly List<(
        string ClientIdentifier,
        InternetProtocolVersionEnum ProtocolVersion,
        Guid ClientId
    )> Addresses = [];

    /// <summary>
    ///     Returns the matching fixture row by identifier, or null if it is absent.
    /// </summary>
    public Task<DnsClientEntity> GetByIdAsync(Guid id, CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the fixture rows into a list and applies the optional predicate in memory.
    /// </summary>
    public Task<IReadOnlyList<DnsClientEntity>> ListAsync(
        Expression<Func<DnsClientEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>Adds the row to the fixture store immediately.</summary>
    public Task AddAsync(DnsClientEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Leaves the list unchanged because callers already mutate the stored reference.
    /// </summary>
    public void Update(DnsClientEntity entity) { }

    /// <summary>Removes the fixture row by reference from the in-memory store.</summary>
    public void Remove(DnsClientEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Resolves the identifier and protocol through the fixture address map to a client row.
    /// </summary>
    public Task<DnsClientEntity> GetByClientIdentifierAsync(
        string clientIdentifier,
        InternetProtocolVersionEnum protocolVersion,
        CancellationToken stoppingToken = default
    )
    {
        Guid? clientId = Addresses
            .Where(address =>
                address.ClientIdentifier == clientIdentifier
                && address.ProtocolVersion == protocolVersion
            )
            .Select(address => (Guid?)address.ClientId)
            .FirstOrDefault();

        return Task.FromResult(
            clientId is null ? null : Items.FirstOrDefault(item => item.Id == clientId)
        );
    }

    // Only the client-level filters are applied here; the presence filters and last-seen
    // ordering are covered by the Entity Framework repository tests.
    /// <summary>
    ///     Applies the supported client filters and pages the rows in creation order.
    /// </summary>
    public Task<IReadOnlyList<DnsClientEntity>> SearchAsync(
        DnsClientSearchCriteria criteria,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientEntity>>([
            .. Items
                .Where(item => Matches(item, criteria))
                .OrderBy(item => item.CreatedAtUtc)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>Counts rows matching the same client filters as the paged query.</summary>
    public Task<int> CountAsync(
        DnsClientSearchCriteria criteria,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => Matches(item, criteria)));

    private static bool Matches(DnsClientEntity item, DnsClientSearchCriteria criteria) =>
        (criteria?.IsFavorite is not { } favorite || item.IsFavorite == favorite)
        && (criteria?.CreatedSinceUtc is not { } since || item.CreatedAtUtc >= since);
}

/// <summary>
///     This class is an in-memory <see cref="IDnsClientGroupRepository" /> for the engine tests.
/// </summary>
public sealed class InMemoryDnsClientGroupRepository : IDnsClientGroupRepository
{
    /// <summary>
    ///     Holds the client groups that tests can seed, mutate and inspect directly.
    /// </summary>
    public readonly List<DnsClientGroupEntity> Items = [];

    /// <summary>
    ///     Returns the matching fixture row by identifier, or null if it is absent.
    /// </summary>
    public Task<DnsClientGroupEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the fixture rows into a list and applies the optional predicate in memory.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupEntity>> ListAsync(
        Expression<Func<DnsClientGroupEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>Adds the row to the fixture store immediately.</summary>
    public Task AddAsync(DnsClientGroupEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Leaves the list unchanged because callers already mutate the stored reference.
    /// </summary>
    public void Update(DnsClientGroupEntity entity) { }

    /// <summary>Removes the fixture row by reference from the in-memory store.</summary>
    public void Remove(DnsClientGroupEntity entity) => Items.Remove(entity);

    /// <summary>Finds the first stored row with the exact name, or null when absent.</summary>
    public Task<DnsClientGroupEntity> FindByNameAsync(
        string name,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Name == name));

    /// <summary>Returns the first row marked as the default group.</summary>
    public Task<DnsClientGroupEntity> GetDefaultAsync(CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.FirstOrDefault(item => item.IsDefault));

    /// <summary>Pages the stored rows in ordinal name order.</summary>
    public Task<IReadOnlyList<DnsClientGroupEntity>> SearchAsync(
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupEntity>>([
            .. Items.OrderBy(item => item.Name, StringComparer.Ordinal).Skip(skip).Take(take),
        ]);

    /// <summary>Returns the complete fixture row count without pagination.</summary>
    public Task<int> CountAsync(CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.Count);
}

/// <summary>
///     This class is an in-memory <see cref="IDnsClientScheduleRepository" /> for the engine
///     tests.
/// </summary>
public sealed class InMemoryDnsClientScheduleRepository : IDnsClientScheduleRepository
{
    /// <summary>
    ///     Holds the client schedule rows that tests can seed, mutate and inspect directly.
    /// </summary>
    public readonly List<DnsClientScheduleEntity> Items = [];

    /// <summary>
    ///     Returns the matching fixture row by identifier, or null if it is absent.
    /// </summary>
    public Task<DnsClientScheduleEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the fixture rows into a list and applies the optional predicate in memory.
    /// </summary>
    public Task<IReadOnlyList<DnsClientScheduleEntity>> ListAsync(
        Expression<Func<DnsClientScheduleEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientScheduleEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>Adds the row to the fixture store immediately.</summary>
    public Task AddAsync(DnsClientScheduleEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Leaves the list unchanged because callers already mutate the stored reference.
    /// </summary>
    public void Update(DnsClientScheduleEntity entity) { }

    /// <summary>Removes the fixture row by reference from the in-memory store.</summary>
    public void Remove(DnsClientScheduleEntity entity) => Items.Remove(entity);

    /// <summary>Returns only the rows assigned to the specified client.</summary>
    public Task<IReadOnlyList<DnsClientScheduleEntity>> ListByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientScheduleEntity>>([
            .. Items.Where(item => item.ClientId == clientId),
        ]);

    /// <summary>Applies pagination to the ordered rows for one client.</summary>
    public Task<IReadOnlyList<DnsClientScheduleEntity>> SearchByClientIdAsync(
        Guid clientId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientScheduleEntity>>([
            .. Items
                .Where(item => item.ClientId == clientId)
                .OrderBy(item => item.CreatedAtUtc)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>Counts all stored rows linked to the specified client.</summary>
    public Task<int> CountByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => item.ClientId == clientId));
}

/// <summary>
///     This class is an in-memory <see cref="IDnsClientGroupScheduleRepository" /> for the engine
///     tests.
/// </summary>
public sealed class InMemoryDnsClientGroupScheduleRepository : IDnsClientGroupScheduleRepository
{
    /// <summary>
    ///     Holds the group schedule rows that tests can seed, mutate and inspect directly.
    /// </summary>
    public readonly List<DnsClientGroupScheduleEntity> Items = [];

    /// <summary>
    ///     Returns the matching fixture row by identifier, or null if it is absent.
    /// </summary>
    public Task<DnsClientGroupScheduleEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the fixture rows into a list and applies the optional predicate in memory.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupScheduleEntity>> ListAsync(
        Expression<Func<DnsClientGroupScheduleEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupScheduleEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>Adds the row to the fixture store immediately.</summary>
    public Task AddAsync(
        DnsClientGroupScheduleEntity entity,
        CancellationToken stoppingToken = default
    )
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Leaves the list unchanged because callers already mutate the stored reference.
    /// </summary>
    public void Update(DnsClientGroupScheduleEntity entity) { }

    /// <summary>Removes the fixture row by reference from the in-memory store.</summary>
    public void Remove(DnsClientGroupScheduleEntity entity) => Items.Remove(entity);

    /// <summary>Returns only the rows assigned to the specified group.</summary>
    public Task<IReadOnlyList<DnsClientGroupScheduleEntity>> ListByClientGroupIdAsync(
        Guid clientGroupId,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupScheduleEntity>>([
            .. Items.Where(item => item.ClientGroupId == clientGroupId),
        ]);

    /// <summary>Applies pagination to the ordered schedules for one group.</summary>
    public Task<IReadOnlyList<DnsClientGroupScheduleEntity>> SearchByClientGroupIdAsync(
        Guid clientGroupId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupScheduleEntity>>([
            .. Items
                .Where(item => item.ClientGroupId == clientGroupId)
                .OrderBy(item => item.CreatedAtUtc)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>Counts all stored schedules linked to the specified group.</summary>
    public Task<int> CountByClientGroupIdAsync(
        Guid clientGroupId,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => item.ClientGroupId == clientGroupId));
}
