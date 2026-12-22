using System.Linq.Expressions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Server.ClientSchedule.Tests;

/// <summary>
///     This class is an in-memory <see cref="IDnsClientAddressRepository" />. The client
///     directory reads every row through <see cref="ListAsync" />; the other lookups are the
///     simple scans these tests never call.
/// </summary>
public sealed class InMemoryDnsClientAddressRepository : IDnsClientAddressRepository
{
    /// <summary>
    ///     Holds the client address bindings that tests can seed, mutate and inspect directly.
    /// </summary>
    public readonly List<DnsClientAddressEntity> Items = [];

    /// <summary>
    ///     Returns the matching fixture row by identifier, or null if it is absent.
    /// </summary>
    public Task<DnsClientAddressEntity> GetByIdAsync(
        Guid id,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.FirstOrDefault(item => item.Id == id));

    /// <summary>
    ///     Copies the fixture rows into a list and applies the optional predicate in memory.
    /// </summary>
    public Task<IReadOnlyList<DnsClientAddressEntity>> ListAsync(
        Expression<Func<DnsClientAddressEntity, bool>> predicate = null,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientAddressEntity>>(
            predicate is null ? [.. Items] : [.. Items.Where(predicate.Compile())]
        );

    /// <summary>Adds the row to the fixture store immediately.</summary>
    public Task AddAsync(DnsClientAddressEntity entity, CancellationToken stoppingToken = default)
    {
        Items.Add(entity);
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Leaves the list unchanged because callers already mutate the stored reference.
    /// </summary>
    public void Update(DnsClientAddressEntity entity) { }

    /// <summary>Removes the fixture row by reference from the in-memory store.</summary>
    public void Remove(DnsClientAddressEntity entity) => Items.Remove(entity);

    /// <summary>Finds a binding by matching identifier and protocol version together.</summary>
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

    /// <summary>Returns only the rows assigned to the specified client.</summary>
    public Task<IReadOnlyList<DnsClientAddressEntity>> ListByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) =>
        Task.FromResult<IReadOnlyList<DnsClientAddressEntity>>([
            .. Items.Where(item => item.ClientId == clientId),
        ]);

    /// <summary>Applies pagination to the ordered rows for one client.</summary>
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

    /// <summary>Counts all stored rows linked to the specified client.</summary>
    public Task<int> CountByClientIdAsync(
        Guid clientId,
        CancellationToken stoppingToken = default
    ) => Task.FromResult(Items.Count(item => item.ClientId == clientId));
}
