using MongoDB.Driver;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Repository;

/// <summary>
///     This class implements <see cref="INotificationChannelRepository" /> against MongoDB.
/// </summary>
/// <param name="context">The context to read collections from.</param>
/// <param name="changeTracker">The change tracker to stage writes onto.</param>
public class NotificationChannelMongoRepository(
    NinlilDnsMongoContext context,
    MongoChangeTracker changeTracker
)
    : MongoRepositoryBase<NotificationChannelEntity>(context.NotificationChannels, changeTracker),
        INotificationChannelRepository
{
    /// <inheritdoc />
    public Task<NotificationChannelEntity> FindByNameAsync(
        string name,
        CancellationToken stoppingToken = default
    ) => Collection.Find(channel => channel.Name == name).FirstOrDefaultAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<NotificationChannelEntity>> ListEnabledAsync(
        CancellationToken stoppingToken = default
    ) => await Collection.Find(subscription => !subscription.IsDisabled).ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<NotificationChannelEntity>> SearchAsync(
        int skip,
        int take,
        NotificationChannelKindEnum? kind = null,
        CancellationToken stoppingToken = default
    ) =>
        await Collection
            .Find(ForKind(kind))
            .SortBy(channel => channel.Name)
            .Skip(skip)
            .Limit(take)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<int> CountAsync(
        NotificationChannelKindEnum? kind = null,
        CancellationToken stoppingToken = default
    ) => (int)await Collection.CountDocumentsAsync(ForKind(kind), cancellationToken: stoppingToken);

    private static FilterDefinition<NotificationChannelEntity> ForKind(
        NotificationChannelKindEnum? kind
    ) =>
        kind is { } value
            ? Builders<NotificationChannelEntity>.Filter.Eq(channel => channel.Kind, value)
            : FilterDefinition<NotificationChannelEntity>.Empty;
}
