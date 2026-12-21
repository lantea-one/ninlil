using Microsoft.EntityFrameworkCore;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Dns.Data.EntityFrameworkCore.Repository;

/// <summary>
///     This class implements <see cref="INotificationChannelRepository" /> against
///     <see cref="NinlilDnsContext" />.
/// </summary>
/// <param name="context">The database context to operate against.</param>
public class NotificationChannelRepository(NinlilDnsContext context)
    : EntityFrameworkRepositoryBase<NotificationChannelEntity>(context),
        INotificationChannelRepository
{
    /// <inheritdoc />
    public Task<NotificationChannelEntity> FindByNameAsync(
        string name,
        CancellationToken stoppingToken = default
    ) => Set.FirstOrDefaultAsync(channel => channel.Name == name, stoppingToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<NotificationChannelEntity>> ListEnabledAsync(
        CancellationToken stoppingToken = default
    ) => await Set.AsNoTracking().Where(channel => !channel.IsDisabled).ToListAsync(stoppingToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<NotificationChannelEntity>> SearchAsync(
        int skip,
        int take,
        NotificationChannelKindEnum? kind = null,
        CancellationToken stoppingToken = default
    ) =>
        await MatchKind(kind)
            .AsNoTracking()
            .OrderBy(channel => channel.Name)
            .Skip(skip)
            .Take(take)
            .ToListAsync(stoppingToken);

    /// <inheritdoc />
    public Task<int> CountAsync(
        NotificationChannelKindEnum? kind = null,
        CancellationToken stoppingToken = default
    ) => MatchKind(kind).CountAsync(stoppingToken);

    private IQueryable<NotificationChannelEntity> MatchKind(NotificationChannelKindEnum? kind) =>
        kind.HasValue ? Set.Where(channel => channel.Kind == kind.Value) : Set;
}
