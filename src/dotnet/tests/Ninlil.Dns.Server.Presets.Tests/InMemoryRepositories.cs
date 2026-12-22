using System.Linq.Expressions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Presets.Tests;

/// <summary>
///     This class is a list-backed <see cref="IDnsFilterListRepository" /> for the preset tests.
///     <see cref="Update" /> does nothing: the stored entity is the same instance the caller
///     changed.
/// </summary>
public sealed class InMemoryDnsFilterListRepository : IDnsFilterListRepository
{
    /// <summary>
    ///     Holds the filter list rows that tests can seed, mutate and inspect directly.
    /// </summary>
    public readonly List<DnsFilterListEntity> Items = [];

    /// <summary>
    ///     Returns the matching fixture row by identifier, or null if it is absent.
    /// </summary>
    public Task<DnsFilterListEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the fixture rows into a list and applies the optional predicate in memory.
    /// </summary>
    public Task<IReadOnlyList<DnsFilterListEntity>> ListAsync(
        Expression<Func<DnsFilterListEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsFilterListEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>Adds the row to the fixture store immediately.</summary>
    public Task AddAsync(DnsFilterListEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Leaves the list unchanged because callers already mutate the stored reference.
    /// </summary>
    public void Update(DnsFilterListEntity entity) { }

    /// <summary>Removes the fixture row by reference from the in-memory store.</summary>
    public void Remove(DnsFilterListEntity entity) => Items.Remove(entity);

    /// <summary>Finds the first stored row with the exact name, or null when absent.</summary>
    public Task<DnsFilterListEntity> FindByNameAsync(
        string name,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Name == name));

    /// <summary>Pages the stored rows in ordinal name order.</summary>
    public Task<IReadOnlyList<DnsFilterListEntity>> SearchAsync(
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsFilterListEntity>>([
            .. Items.OrderBy(item => item.Name, StringComparer.Ordinal).Skip(skip).Take(take),
        ]);

    /// <summary>Returns the complete fixture row count without pagination.</summary>
    public Task<int> CountAsync(CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.Count);
}

/// <summary>
///     This class is a list-backed <see cref="IDnsClientGroupRepository" /> for the preset tests.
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
///     This class is a list-backed <see cref="IDnsClientGroupListAssignmentRepository" /> for the
///     preset tests.
/// </summary>
public sealed class InMemoryDnsClientGroupListAssignmentRepository
    : IDnsClientGroupListAssignmentRepository
{
    /// <summary>
    ///     Holds the group filter list assignments that tests can seed, mutate and inspect
    ///     directly.
    /// </summary>
    public readonly List<DnsClientGroupListAssignmentEntity> Items = [];

    /// <summary>
    ///     Returns the matching fixture row by identifier, or null if it is absent.
    /// </summary>
    public Task<DnsClientGroupListAssignmentEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the fixture rows into a list and applies the optional predicate in memory.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupListAssignmentEntity>> ListAsync(
        Expression<Func<DnsClientGroupListAssignmentEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupListAssignmentEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>Adds the row to the fixture store immediately.</summary>
    public Task AddAsync(
        DnsClientGroupListAssignmentEntity entity,
        CancellationToken stoppingToken = default
    )
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Leaves the list unchanged because callers already mutate the stored reference.
    /// </summary>
    public void Update(DnsClientGroupListAssignmentEntity entity) { }

    /// <summary>Removes the fixture row by reference from the in-memory store.</summary>
    public void Remove(DnsClientGroupListAssignmentEntity entity) => Items.Remove(entity);

    /// <summary>Returns the filter list assignments for the specified group.</summary>
    public Task<IReadOnlyList<DnsClientGroupListAssignmentEntity>> ListByGroupIdAsync(
        Guid clientGroupId,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupListAssignmentEntity>>([
            .. Items.Where(item => item.ClientGroupId == clientGroupId),
        ]);

    /// <summary>Applies pagination to the ordered assignments for one group.</summary>
    public Task<IReadOnlyList<DnsClientGroupListAssignmentEntity>> SearchByGroupIdAsync(
        Guid clientGroupId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupListAssignmentEntity>>([
            .. Items
                .Where(item => item.ClientGroupId == clientGroupId)
                .OrderBy(item => item.CreatedAtUtc)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>Counts all stored assignments linked to the specified group.</summary>
    public Task<int> CountByGroupIdAsync(
        Guid clientGroupId,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => item.ClientGroupId == clientGroupId));
}

/// <summary>
///     This class is an <see cref="IUnitOfWork" /> that saves nothing and counts
///     <see cref="SaveChangesAsync" /> calls, so tests can check how often changes are committed.
/// </summary>
public sealed class InMemoryUnitOfWork : IUnitOfWork
{
    /// <summary>Records how often the applier requests a commit.</summary>
    public int SaveChangesCallCount { get; private set; }

    /// <summary>
    ///     Increments the commit counter because fixture rows already reflect each write.
    /// </summary>
    public Task<int> SaveChangesAsync(CancellationToken stoppingToken = default)
    {
        SaveChangesCallCount++;
        return Task.FromResult(0);
    }
}
