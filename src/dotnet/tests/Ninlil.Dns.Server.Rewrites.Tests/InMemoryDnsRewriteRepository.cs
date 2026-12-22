using System.Linq.Expressions;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.Rewrites.Tests;

/// <summary>
///     This class is an in-memory <see cref="IDnsRewriteRepository" /> that
///     <see cref="DnsRewriteEngineTests" /> fills directly through <see cref="Items" />.
/// </summary>
public sealed class InMemoryDnsRewriteRepository : IDnsRewriteRepository
{
    /// <summary>
    ///     Holds the rewrite rows that tests can seed, mutate and inspect directly.
    /// </summary>
    public readonly List<DnsRewriteEntity> Items = [];

    /// <summary>
    ///     Returns the matching fixture row by identifier, or null if it is absent.
    /// </summary>
    public Task<DnsRewriteEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the fixture rows into a list and applies the optional predicate in memory.
    /// </summary>
    public Task<IReadOnlyList<DnsRewriteEntity>> ListAsync(
        Expression<Func<DnsRewriteEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsRewriteEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>Adds the row to the fixture store immediately.</summary>
    public Task AddAsync(DnsRewriteEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Leaves the list unchanged because callers already mutate the stored reference.
    /// </summary>
    public void Update(DnsRewriteEntity entity) { }

    /// <summary>Removes the fixture row by reference from the in-memory store.</summary>
    public void Remove(DnsRewriteEntity entity) => Items.Remove(entity);

    /// <summary>Supplies the rewrite cache with only the enabled rules in the fixture.</summary>
    public Task<IReadOnlyList<DnsRewriteEntity>> ListEnabledAsync(
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsRewriteEntity>>([
            .. Items.Where(item => !item.IsDisabled),
        ]);

    /// <summary>Orders by domain and creation time before paging the rewrite rows.</summary>
    public Task<IReadOnlyList<DnsRewriteEntity>> SearchAsync(
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsRewriteEntity>>([
            .. Items
                .OrderBy(item => item.Domain, StringComparer.Ordinal)
                .ThenBy(item => item.CreatedAtUtc)
                .Skip(skip)
                .Take(take),
        ]);

    /// <summary>Returns the complete fixture row count without pagination.</summary>
    public Task<int> CountAsync(CancellationToken stoppingToken = default) =>
        Task.FromResult(Items.Count);
}
