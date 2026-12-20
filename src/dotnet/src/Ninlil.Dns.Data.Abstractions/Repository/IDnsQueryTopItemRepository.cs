using Ninlil.Dns.Data.Abstractions.Enum;

// Define our namespace.
namespace Ninlil.Dns.Data.Abstractions.Repository;

/// <summary>Stores hourly query counts for dashboard top lists independently of query logging.</summary>
public interface IDnsQueryTopItemRepository
{
    /// <summary>Adds each count atomically to its bucket, creating missing rows. Commits immediately.</summary>
    Task AddAsync(
        IReadOnlyCollection<DnsQueryTopIncrement> increments,
        CancellationToken stoppingToken = default
    );

    /// <summary>Reads the most frequent keys in [fromUtc, toUtc), descending by count and then ascending by key. A null node selects all nodes.</summary>
    Task<IReadOnlyList<DnsQueryTopItem>> TopAsync(
        DnsQueryTopKindEnum kind,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        int take,
        Guid? nodeId,
        CancellationToken stoppingToken = default
    );

    /// <summary>Immediately removes every hourly bucket that starts before the cutoff.</summary>
    Task<long> DeleteOlderThanAsync(
        DateTimeOffset cutoffUtc,
        CancellationToken stoppingToken = default
    );
}
