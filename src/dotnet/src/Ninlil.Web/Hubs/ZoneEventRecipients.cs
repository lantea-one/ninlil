using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;

// Define our namespace.
namespace Ninlil.Web.Hubs;

/// <summary>
///     Tracks this host's connections that can read zone events. The sender checks grants on
///     the primary at delivery so a scope change also takes effect on existing connections.
/// </summary>
/// <param name="scopes">Opens a primary read scope for each delivery.</param>
public sealed class ZoneEventRecipients(IServiceScopeFactory scopes)
{
    private const int AccountsPerRead = 128;
    private readonly ConcurrentDictionary<string, Guid> connections = new();

    internal void Register(string connectionId, Guid userId) => connections[connectionId] = userId;

    internal void Remove(string connectionId) => connections.TryRemove(connectionId, out _);

    internal async Task<IReadOnlyList<string>> FindAsync(
        Guid zoneId,
        CancellationToken stoppingToken
    )
    {
        if (connections.IsEmpty)
            return [];

        KeyValuePair<string, Guid>[] connected = connections.ToArray();
        HashSet<Guid> permitted = [];
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        IUserRepository users = scope.ServiceProvider.GetRequiredService<IUserRepository>();

        // One check per account covers all of its open tabs. Batching bounds the number of
        // IDs passed to a query when many users are connected.
        foreach (
            Guid[] accountIds in connected
                .Select(pair => pair.Value)
                .Distinct()
                .Chunk(AccountsPerRead)
        )
        {
            IReadOnlyList<UserEntity> accounts = await users.ListAsync(
                user => accountIds.Contains(user.Id) && !user.IsDisabled,
                stoppingToken
            );
            foreach (UserEntity user in accounts)
                if (user.AllowedZoneIds is null || user.AllowedZoneIds.Contains(zoneId))
                    permitted.Add(user.Id);
        }

        return
        [
            .. connected.Where(pair => permitted.Contains(pair.Value)).Select(pair => pair.Key),
        ];
    }
}
