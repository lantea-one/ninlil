using System.Linq.Expressions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering.Tests;

// In-memory repositories for the filtering tests. Each keeps its rows in a public Items list
// (plus Addresses for clients) that tests fill directly; saves need no unit of work.

/// <summary>
///     This class is an in-memory <see cref="IDnsFilterListRepository" />.
/// </summary>
public sealed class InMemoryDnsFilterListRepository : IDnsFilterListRepository
{
    /// <summary>
    ///     Stores the filter list rows directly so tests can seed the repository and inspect
    ///     changes.
    /// </summary>
    public readonly List<DnsFilterListEntity> Items = [];

    /// <summary>
    ///     Returns the filter list row with the requested identifier if one exists.
    /// </summary>
    public Task<DnsFilterListEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the filter list rows, applying a supplied predicate when present.
    /// </summary>
    public Task<IReadOnlyList<DnsFilterListEntity>> ListAsync(
        Expression<Func<DnsFilterListEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsFilterListEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>
    ///     Adds the filter list row to the in-memory fixture.
    /// </summary>
    public Task AddAsync(DnsFilterListEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Keeps edits in the stored filter list instance since it is already held by reference.
    /// </summary>
    public void Update(DnsFilterListEntity entity) { }

    /// <summary>
    ///     Removes the filter list row so subsequent fixture reads omit it.
    /// </summary>
    public void Remove(DnsFilterListEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Looks up a list by its exact configured name.
    /// </summary>
    public Task<DnsFilterListEntity> FindByNameAsync(
        string name,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Name == name));

    /// <summary>
    ///     Pages list definitions in ordinal name order.
    /// </summary>
    public Task<IReadOnlyList<DnsFilterListEntity>> SearchAsync(
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsFilterListEntity>>([
            .. Items.OrderBy(item => item.Name, StringComparer.Ordinal).Skip(skip).Take(take),
        ]);

    /// <summary>
    ///     Returns the count of all list definitions in the fixture.
    /// </summary>
    public Task<int> CountAsync(CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.Count);
}

/// <summary>
///     This class is an in-memory <see cref="IDnsFilterListEntryRepository" />, including the
///     wholesale entry replacement the refresh service uses.
/// </summary>
public sealed class InMemoryDnsFilterListEntryRepository : IDnsFilterListEntryRepository
{
    /// <summary>
    ///     Stores the list entry rows directly so tests can seed the repository and inspect
    ///     changes.
    /// </summary>
    public readonly List<DnsFilterListEntryEntity> Items = [];

    /// <summary>
    ///     This field records the list id of every <see cref="ListByListIdAsync" /> call, so a test
    ///     can tell which lists an index rebuild read.
    /// </summary>
    public readonly List<Guid> LoadedListIds = [];

    /// <summary>
    ///     This field is the notifier <see cref="ReplaceEntriesAsync" /> raises the entry-change
    ///     signal on, as the real repositories do when the replace commits. A test sets it to
    ///     cover code that reacts to that signal; <see langword="null" /> raises none.
    /// </summary>
    public IEntityChangeNotifier Notifier;

    /// <summary>
    ///     Returns the list entry row with the requested identifier if one exists.
    /// </summary>
    public Task<DnsFilterListEntryEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the list entry rows, applying a supplied predicate when present.
    /// </summary>
    public Task<IReadOnlyList<DnsFilterListEntryEntity>> ListAsync(
        Expression<Func<DnsFilterListEntryEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsFilterListEntryEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>
    ///     Adds the list entry row to the in-memory fixture.
    /// </summary>
    public Task AddAsync(DnsFilterListEntryEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Keeps edits in the stored list entry instance since it is already held by reference.
    /// </summary>
    public void Update(DnsFilterListEntryEntity entity) { }

    /// <summary>
    ///     Removes the list entry row so subsequent fixture reads omit it.
    /// </summary>
    public void Remove(DnsFilterListEntryEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Returns entries for the requested list and records that the list data was loaded.
    /// </summary>
    public Task<IReadOnlyList<DnsFilterListEntryEntity>> ListByListIdAsync(
        Guid listId,
        CancellationToken stoppingToken = default
    )
    {
        lock (LoadedListIds)
            LoadedListIds.Add(listId);

        return Task.FromResult<IReadOnlyList<DnsFilterListEntryEntity>>([
            .. Items.Where(item => item.ListId == listId),
        ]);
    }

    /// <summary>
    ///     Pages one list's entries in ordinal value order.
    /// </summary>
    public Task<IReadOnlyList<DnsFilterListEntryEntity>> SearchByListIdAsync(
        Guid listId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsFilterListEntryEntity>>([
            .. Items
                .Where(item => item.ListId == listId)
                .OrderBy(item => item.Value, StringComparer.Ordinal)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>
    ///     Counts the entries attached to the requested list.
    /// </summary>
    public Task<int> CountByListIdAsync(Guid listId, CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.Count(item => item.ListId == listId));

    /// <summary>
    ///     Replaces the entries belonging to one list while retaining rows for other lists.
    /// </summary>
    public Task ReplaceEntriesAsync(
        Guid listId,
        IReadOnlyList<DnsFilterListReplacementEntry> entries,
        CancellationToken stoppingToken = default
    )
    {
        Items.RemoveAll(item => item.ListId == listId);
        Items.AddRange(
            entries.Select(entry => new DnsFilterListEntryEntity
            {
                Id = Guid.NewGuid(),
                ListId = listId,
                Value = entry.Value,
                IsException = entry.IsException,
            })
        );
        Notifier?.NotifyChanged([typeof(DnsFilterListEntryEntity)]);
        return Task.CompletedTask;
    }
}

/// <summary>
///     This class is an in-memory <see cref="IDnsClientGroupRepository" />.
/// </summary>
public sealed class InMemoryDnsClientGroupRepository : IDnsClientGroupRepository
{
    /// <summary>
    ///     Stores the client group rows directly so tests can seed the repository and inspect
    ///     changes.
    /// </summary>
    public readonly List<DnsClientGroupEntity> Items = [];

    /// <summary>
    ///     Returns the client group row with the requested identifier if one exists.
    /// </summary>
    public Task<DnsClientGroupEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the client group rows, applying a supplied predicate when present.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupEntity>> ListAsync(
        Expression<Func<DnsClientGroupEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>
    ///     Adds the client group row to the in-memory fixture.
    /// </summary>
    public Task AddAsync(DnsClientGroupEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Keeps edits in the stored client group instance since it is already held by reference.
    /// </summary>
    public void Update(DnsClientGroupEntity entity) { }

    /// <summary>
    ///     Removes the client group row so subsequent fixture reads omit it.
    /// </summary>
    public void Remove(DnsClientGroupEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Returns the group with the exact configured name when present.
    /// </summary>
    public Task<DnsClientGroupEntity> FindByNameAsync(
        string name,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Name == name));

    /// <summary>
    ///     Returns the group marked as the default or null when none is configured.
    /// </summary>
    public Task<DnsClientGroupEntity> GetDefaultAsync(CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.FirstOrDefault(item => item.IsDefault));

    /// <summary>
    ///     Pages client groups in ordinal name order.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupEntity>> SearchAsync(
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupEntity>>([
            .. Items.OrderBy(item => item.Name, StringComparer.Ordinal).Skip(skip).Take(take),
        ]);

    /// <summary>
    ///     Returns the number of groups in the fixture.
    /// </summary>
    public Task<int> CountAsync(CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.Count);
}

/// <summary>
///     This class is an in-memory <see cref="IDnsClientGroupNetworkRepository" />.
/// </summary>
public sealed class InMemoryDnsClientGroupNetworkRepository : IDnsClientGroupNetworkRepository
{
    /// <summary>
    ///     Stores the group network rows directly so tests can seed the repository and inspect
    ///     changes.
    /// </summary>
    public readonly List<DnsClientGroupNetworkEntity> Items = [];

    /// <summary>
    ///     Returns the group network row with the requested identifier if one exists.
    /// </summary>
    public Task<DnsClientGroupNetworkEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the group network rows, applying a supplied predicate when present.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupNetworkEntity>> ListAsync(
        Expression<Func<DnsClientGroupNetworkEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupNetworkEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>
    ///     Adds the group network row to the in-memory fixture.
    /// </summary>
    public Task AddAsync(
        DnsClientGroupNetworkEntity entity,
        CancellationToken stoppingToken = default
    )
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Keeps edits in the stored group network instance since it is already held by reference.
    /// </summary>
    public void Update(DnsClientGroupNetworkEntity entity) { }

    /// <summary>
    ///     Removes the group network row so subsequent fixture reads omit it.
    /// </summary>
    public void Remove(DnsClientGroupNetworkEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Returns selectors belonging to the requested group.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupNetworkEntity>> ListByGroupIdAsync(
        Guid clientGroupId,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupNetworkEntity>>([
            .. Items.Where(item => item.ClientGroupId == clientGroupId),
        ]);

    /// <summary>
    ///     Pages selectors for one group in ordinal CIDR order.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupNetworkEntity>> SearchByGroupIdAsync(
        Guid clientGroupId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupNetworkEntity>>([
            .. Items
                .Where(item => item.ClientGroupId == clientGroupId)
                .OrderBy(item => item.Cidr, StringComparer.Ordinal)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>
    ///     Counts selectors attached to the requested group.
    /// </summary>
    public Task<int> CountByGroupIdAsync(
        Guid clientGroupId,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => item.ClientGroupId == clientGroupId));
}

/// <summary>
///     This class is an in-memory <see cref="IDnsClientGroupListAssignmentRepository" />.
/// </summary>
public sealed class InMemoryDnsClientGroupListAssignmentRepository
    : IDnsClientGroupListAssignmentRepository
{
    /// <summary>
    ///     Stores the group list assignment rows directly so tests can seed the repository and
    ///     inspect changes.
    /// </summary>
    public readonly List<DnsClientGroupListAssignmentEntity> Items = [];

    /// <summary>
    ///     Returns the group list assignment row with the requested identifier if one exists.
    /// </summary>
    public Task<DnsClientGroupListAssignmentEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the group list assignment rows, applying a supplied predicate when present.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupListAssignmentEntity>> ListAsync(
        Expression<Func<DnsClientGroupListAssignmentEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupListAssignmentEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>
    ///     Adds the group list assignment row to the in-memory fixture.
    /// </summary>
    public Task AddAsync(
        DnsClientGroupListAssignmentEntity entity,
        CancellationToken stoppingToken = default
    )
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Keeps edits in the stored group list assignment instance since it is already held by
    ///     reference.
    /// </summary>
    public void Update(DnsClientGroupListAssignmentEntity entity) { }

    /// <summary>
    ///     Removes the group list assignment row so subsequent fixture reads omit it.
    /// </summary>
    public void Remove(DnsClientGroupListAssignmentEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Returns the list links belonging to the requested group.
    /// </summary>
    public Task<IReadOnlyList<DnsClientGroupListAssignmentEntity>> ListByGroupIdAsync(
        Guid clientGroupId,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientGroupListAssignmentEntity>>([
            .. Items.Where(item => item.ClientGroupId == clientGroupId),
        ]);

    /// <summary>
    ///     Pages group-to-list links in creation order.
    /// </summary>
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

    /// <summary>
    ///     Counts the links attached to the requested group.
    /// </summary>
    public Task<int> CountByGroupIdAsync(
        Guid clientGroupId,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => item.ClientGroupId == clientGroupId));
}

/// <summary>
///     This class is an in-memory <see cref="IDnsClientRepository" />, enough for the engine to
///     resolve a client from its identifier.
/// </summary>
public sealed class InMemoryDnsClientRepository : IDnsClientRepository
{
    /// <summary>
    ///     Stores the client rows directly so tests can seed the repository and inspect changes.
    /// </summary>
    public readonly List<DnsClientEntity> Items = [];

    /// <summary>
    ///     This field stands in for the <c>DnsClientAddressEntity</c> table that
    ///     <see cref="GetByClientIdentifierAsync" /> joins through in production. A test fills it
    ///     (see <c>Fixture.AddClient</c>) along with adding the client to <see cref="Items" />.
    /// </summary>
    public readonly List<(
        string ClientIdentifier,
        InternetProtocolVersionEnum ProtocolVersion,
        Guid ClientId
    )> Addresses = [];

    /// <summary>
    ///     Returns the client row with the requested identifier if one exists.
    /// </summary>
    public Task<DnsClientEntity> GetByIdAsync(Guid id, CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the client rows, applying a supplied predicate when present.
    /// </summary>
    public Task<IReadOnlyList<DnsClientEntity>> ListAsync(
        Expression<Func<DnsClientEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>
    ///     Adds the client row to the in-memory fixture.
    /// </summary>
    public Task AddAsync(DnsClientEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Keeps edits in the stored client instance since it is already held by reference.
    /// </summary>
    public void Update(DnsClientEntity entity) { }

    /// <summary>
    ///     Removes the client row so subsequent fixture reads omit it.
    /// </summary>
    public void Remove(DnsClientEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Finds a client through an identifier binding in the requested address family.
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

    // Only the client-level filters are honored here; presence filters and last-seen ordering
    // are covered by the repository tests.
    /// <summary>
    ///     Filters the clients using the requested criteria before paging them in creation order.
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

    /// <summary>
    ///     Applies the same criteria as the paged query when counting clients.
    /// </summary>
    public Task<int> CountAsync(
        DnsClientSearchCriteria criteria,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => Matches(item, criteria)));

    private static bool Matches(DnsClientEntity item, DnsClientSearchCriteria criteria) =>
        (criteria?.IsFavorite is not { } favorite || item.IsFavorite == favorite)
        && (criteria?.CreatedSinceUtc is not { } since || item.CreatedAtUtc >= since);
}

/// <summary>
///     This class is an in-memory <see cref="IDnsClientListAssignmentRepository" />.
/// </summary>
public sealed class InMemoryDnsClientListAssignmentRepository : IDnsClientListAssignmentRepository
{
    /// <summary>
    ///     Stores the client list assignment rows directly so tests can seed the repository and
    ///     inspect changes.
    /// </summary>
    public readonly List<DnsClientListAssignmentEntity> Items = [];

    /// <summary>
    ///     Returns the client list assignment row with the requested identifier if one exists.
    /// </summary>
    public Task<DnsClientListAssignmentEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the client list assignment rows, applying a supplied predicate when present.
    /// </summary>
    public Task<IReadOnlyList<DnsClientListAssignmentEntity>> ListAsync(
        Expression<Func<DnsClientListAssignmentEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientListAssignmentEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>
    ///     Adds the client list assignment row to the in-memory fixture.
    /// </summary>
    public Task AddAsync(
        DnsClientListAssignmentEntity entity,
        CancellationToken stoppingToken = default
    )
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Keeps edits in the stored client list assignment instance since it is already held by
    ///     reference.
    /// </summary>
    public void Update(DnsClientListAssignmentEntity entity) { }

    /// <summary>
    ///     Removes the client list assignment row so subsequent fixture reads omit it.
    /// </summary>
    public void Remove(DnsClientListAssignmentEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Returns the list links belonging to the requested client.
    /// </summary>
    public Task<IReadOnlyList<DnsClientListAssignmentEntity>> ListByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientListAssignmentEntity>>([
            .. Items.Where(item => item.ClientId == clientId),
        ]);

    /// <summary>
    ///     Pages direct client-to-list links in creation order.
    /// </summary>
    public Task<IReadOnlyList<DnsClientListAssignmentEntity>> SearchByClientIdAsync(
        Guid clientId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientListAssignmentEntity>>([
            .. Items
                .Where(item => item.ClientId == clientId)
                .OrderBy(item => item.CreatedAtUtc)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>
    ///     Counts the list links attached to the requested client.
    /// </summary>
    public Task<int> CountByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => item.ClientId == clientId));
}

/// <summary>
///     This class is an in-memory <see cref="IDnsClientAddressRepository" />. The client
///     directory reads every row through <see cref="ListAsync" />; the other lookups are the
///     simple scans the filtering tests never call.
/// </summary>
public sealed class InMemoryDnsClientAddressRepository : IDnsClientAddressRepository
{
    /// <summary>
    ///     Stores the client address rows directly so tests can seed the repository and inspect
    ///     changes.
    /// </summary>
    public readonly List<DnsClientAddressEntity> Items = [];

    /// <summary>
    ///     Returns the client address row with the requested identifier if one exists.
    /// </summary>
    public Task<DnsClientAddressEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the client address rows, applying a supplied predicate when present.
    /// </summary>
    public Task<IReadOnlyList<DnsClientAddressEntity>> ListAsync(
        Expression<Func<DnsClientAddressEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientAddressEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>
    ///     Adds the client address row to the in-memory fixture.
    /// </summary>
    public Task AddAsync(DnsClientAddressEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Keeps edits in the stored client address instance since it is already held by reference.
    /// </summary>
    public void Update(DnsClientAddressEntity entity) { }

    /// <summary>
    ///     Removes the client address row so subsequent fixture reads omit it.
    /// </summary>
    public void Remove(DnsClientAddressEntity entity) => Items.Remove(entity);

    /// <summary>
    ///     Looks up an observed identifier in its protocol address space.
    /// </summary>
    public Task<DnsClientAddressEntity> GetByIdentifierAsync(
        string clientIdentifier,
        InternetProtocolVersionEnum protocolVersion,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult(
            Items.FirstOrDefault(item =>
                item.ClientIdentifier == clientIdentifier && item.ProtocolVersion == protocolVersion
            )
        );

    /// <summary>
    ///     Returns address associations for the requested client.
    /// </summary>
    public Task<IReadOnlyList<DnsClientAddressEntity>> ListByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientAddressEntity>>([
            .. Items.Where(item => item.ClientId == clientId),
        ]);

    /// <summary>
    ///     Pages one client's address associations in creation order.
    /// </summary>
    public Task<IReadOnlyList<DnsClientAddressEntity>> SearchByClientIdAsync(
        Guid clientId,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientAddressEntity>>([
            .. Items
                .Where(item => item.ClientId == clientId)
                .OrderBy(item => item.CreatedAtUtc)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>
    ///     Counts the addresses attached to the requested client.
    /// </summary>
    public Task<int> CountByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => item.ClientId == clientId));
}

/// <summary>
///     This class is an <see cref="IUnitOfWork" /> that saves nothing, since the in-memory
///     repositories apply changes immediately.
/// </summary>
public sealed class NoOpUnitOfWork : IUnitOfWork
{
    /// <summary>
    ///     Reports zero saved database rows because updates already affect the in-memory
    ///     repository.
    /// </summary>
    public Task<int> SaveChangesAsync(CancellationToken stoppingToken = default) =>
        Task.FromResult(0);
}
