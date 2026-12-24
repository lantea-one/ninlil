using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Repository;

/// <summary>Queries and expires application log entries in relational storage.</summary>
/// <param name="context">The database context to operate against.</param>
public class LogRepository(NinlilDnsContext context)
    : EntityFrameworkRepositoryBase<LogEntity>(context),
        ILogRepository
{
    /// <inheritdoc />
    public async Task<IReadOnlyList<LogEntity>> SearchAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        LogSeverityEnum minimumSeverity,
        string category,
        int skip,
        int take,
        CancellationToken stoppingToken = default
    ) =>
        await Filter(fromUtc, toUtc, minimumSeverity, category)
            .OrderByDescending(log => log.TimestampUtc)
            .ThenByDescending(log => log.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public Task<int> CountAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        LogSeverityEnum minimumSeverity,
        string category,
        CancellationToken stoppingToken = default
    ) => Filter(fromUtc, toUtc, minimumSeverity, category).CountAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<int> DeleteOlderThanAsync(
        DateTimeOffset beforeUtc,
        string category,
        int take,
        CancellationToken stoppingToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        if (take <= 0)
            return 0;

        Context.EnsureWritable("Deleting expired application logs");
        beforeUtc = beforeUtc.ToUniversalTime();
        IQueryable<LogEntity> expired = InCategory(Set, category)
            .Where(log => log.TimestampUtc < beforeUtc);
        // Selecting IDs first avoids deleting from a limited subquery over the same table,
        // which MySQL does not support. Recheck the cutoff and category when deleting.
        List<Guid> ids = await expired
            .OrderBy(log => log.TimestampUtc)
            .ThenBy(log => log.Id)
            .Take(take)
            .Select(log => log.Id)
            .ToListAsync(stoppingToken);
        int deleted = 0;
        foreach (Guid[] batch in ids.Chunk(1000))
            deleted += await expired
                .Where(log => batch.Contains(log.Id))
                .ExecuteDeleteAsync(stoppingToken);
        return deleted;
    }

    private IQueryable<LogEntity> Filter(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        LogSeverityEnum minimumSeverity,
        string category
    )
    {
        fromUtc = fromUtc.ToUniversalTime();
        toUtc = toUtc.ToUniversalTime();
        // Severity is stored by name. Match an ordered enum range by membership in its names.
        LogSeverityEnum[] levels = Enum.GetValues<LogSeverityEnum>()
            .Where(level => level >= minimumSeverity)
            .ToArray();
        IQueryable<LogEntity> query = Set.AsNoTracking()
            .Where(log =>
                log.TimestampUtc >= fromUtc
                && log.TimestampUtc <= toUtc
                && levels.Contains(log.Severity)
            );
        return string.IsNullOrWhiteSpace(category) ? query : InCategory(query, category);
    }

    private IQueryable<LogEntity> InCategory(IQueryable<LogEntity> query, string category)
    {
        // Preserve an index seek on the stored category. The second predicate distinguishes
        // case and trailing spaces on engines where the default collation ignores either.
        query = query.Where(log => log.Category == category);
        string delimited = category + ".";
        if (Context.Database.IsMySql())
            return query.Where(log =>
                EF.Functions.Collate(log.Category + ".", "utf8mb4_bin") == delimited
            );
        if (Context.Database.IsSqlServer())
            return query.Where(log =>
                EF.Functions.Collate(log.Category + ".", "Latin1_General_100_BIN2") == delimited
            );
        return query;
    }
}
