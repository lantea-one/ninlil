using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>Queries and expires application log entries in MongoDB.</summary>
/// <param name="context">The context to read collections from.</param>
/// <param name="changeTracker">The change tracker to stage writes onto.</param>
public class LogMongoRepository(NinlilDnsMongoContext context, MongoChangeTracker changeTracker)
    : MongoRepositoryBase<LogEntity>(context.Logs, changeTracker),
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
        await Collection
            .Find(Filter(fromUtc, toUtc, minimumSeverity, category))
            .SortByDescending(log => log.TimestampUtc)
            .ThenByDescending(log => log.Id)
            .Skip(skip)
            .Limit(take)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<int> CountAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        LogSeverityEnum minimumSeverity,
        string category,
        CancellationToken stoppingToken = default
    ) =>
        checked(
            (int)
                await Collection.CountDocumentsAsync(
                    Filter(fromUtc, toUtc, minimumSeverity, category),
                    cancellationToken: stoppingToken
                )
        );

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

        context.EnsureWritable("Delete expired application logs");
        FilterDefinitionBuilder<LogEntity> filter = Builders<LogEntity>.Filter;
        FilterDefinition<LogEntity> expired =
            filter.Eq(log => log.Category, category)
            & filter.Lt(log => log.TimestampUtc, beforeUtc);
        List<Guid> ids = await Collection
            .Find(expired)
            .SortBy(log => log.TimestampUtc)
            .ThenBy(log => log.Id)
            .Limit(take)
            .Project(log => log.Id)
            .ToListAsync(stoppingToken);
        int deleted = 0;
        foreach (Guid[] batch in ids.Chunk(1000))
        {
            DeleteResult result = await Collection.DeleteManyAsync(
                expired & filter.In(log => log.Id, batch),
                stoppingToken
            );
            deleted += (int)result.DeletedCount;
        }
        return deleted;
    }

    private static FilterDefinition<LogEntity> Filter(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        LogSeverityEnum minimumSeverity,
        string category
    )
    {
        FilterDefinitionBuilder<LogEntity> filter = Builders<LogEntity>.Filter;
        // The collection stores severity names, whose lexical order differs from severity.
        IEnumerable<LogSeverityEnum> levels = Enum.GetValues<LogSeverityEnum>()
            .Where(level => level >= minimumSeverity);
        FilterDefinition<LogEntity> result =
            filter.Gte(log => log.TimestampUtc, fromUtc)
            & filter.Lte(log => log.TimestampUtc, toUtc)
            & filter.In(log => log.Severity, levels);
        return string.IsNullOrWhiteSpace(category)
            ? result
            : result & filter.Eq(log => log.Category, category);
    }
}
