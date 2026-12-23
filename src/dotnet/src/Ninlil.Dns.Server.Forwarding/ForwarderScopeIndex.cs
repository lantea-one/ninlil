using Microsoft.Extensions.DependencyInjection;
using Ninlil.Dns.Common.Net;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.ClientIdentity;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding;

/// <summary>
///     This index holds the node-local part of a forwarder snapshot. All enabled group
///     memberships matter even when a group has no forwarders, because any such match
///     excludes the default group. Network text is parsed only when loading a snapshot.
/// </summary>
internal sealed class ForwarderScopeIndex
{
    private readonly Dictionary<Guid, ForwarderSet> _clients = [];
    private readonly Dictionary<Guid, ForwarderSet> _groups = [];
    private readonly HashSet<Guid> _enabledGroups = [];
    private readonly List<Rule> _rules = [];
    private ForwarderSet _defaultGroup;

    /// <summary>One membership rule, paired with the set its group can supply.</summary>
    private sealed record Rule(NetworkEntry Network, string Label, ForwarderSet Set);

    internal IEnumerable<string> Definitions =>
        _clients.Values.Concat(_groups.Values).SelectMany(set => set.Definitions);

    internal static async Task<ForwarderScopeIndex> LoadAsync(
        IServiceProvider services,
        IReadOnlyList<DnsForwarderEntity> rows,
        CancellationToken stoppingToken
    )
    {
        if (!rows.Any(row => row.ClientId.HasValue || row.ClientGroupId.HasValue))
            return null;

        ForwarderScopeIndex index = new();
        // Only active owners contribute endpoints to background health probes.
        var byClient = rows.Where(row => row.ClientId.HasValue && !row.ClientGroupId.HasValue)
            .ToLookup(row => row.ClientId.Value);
        if (byClient.Count > 0)
        {
            Guid[] ids = [.. byClient.Select(group => group.Key)];
            IReadOnlyList<DnsClientEntity> owners = await services
                .GetRequiredService<IDnsClientRepository>()
                .ListAsync(client => !client.IsDisabled && ids.Contains(client.Id), stoppingToken);
            foreach (DnsClientEntity owner in owners)
                index._clients.Add(
                    owner.Id,
                    ForwarderSet.FromRows(byClient[owner.Id], $"client:{owner.Id:N}")
                );
        }

        if (!rows.Any(row => row.ClientGroupId.HasValue))
            return index;

        IReadOnlyList<DnsClientGroupEntity> groups = await services
            .GetRequiredService<IDnsClientGroupRepository>()
            .ListAsync(null, stoppingToken);
        foreach (DnsClientGroupEntity group in groups)
            if (!group.IsDisabled)
                index._enabledGroups.Add(group.Id);

        Dictionary<Guid, int> priority = [];
        foreach (
            var group in rows.Where(row => row.ClientGroupId.HasValue && !row.ClientId.HasValue)
                .GroupBy(row => row.ClientGroupId.Value)
        )
        {
            if (!index._enabledGroups.Contains(group.Key))
                continue;
            index._groups.Add(group.Key, ForwarderSet.FromRows(group, $"group:{group.Key:N}"));
            priority.Add(group.Key, group.First().SortOrder);
        }

        if (groups.FirstOrDefault(group => group.IsDefault) is { } fallback)
            index._defaultGroup = index._groups.GetValueOrDefault(fallback.Id);

        IReadOnlyList<DnsClientGroupNetworkEntity> networks = await services
            .GetRequiredService<IDnsClientGroupNetworkRepository>()
            .ListAsync(null, stoppingToken);
        HashSet<Guid> matchable =
        [
            .. groups
                .Where(group => !group.IsDefault && !group.IsDisabled)
                .Select(group => group.Id),
        ];
        // Choose one complete group set. Interleaving several groups' servers could send
        // the same client's questions to different policies on successive queries.
        foreach (
            DnsClientGroupNetworkEntity row in networks
                .Where(row => matchable.Contains(row.ClientGroupId))
                .OrderBy(row => priority.GetValueOrDefault(row.ClientGroupId, int.MaxValue))
                .ThenBy(row => row.ClientGroupId)
        )
        {
            NetworkEntry.TryParse(row.Cidr, out NetworkEntry network);
            index._rules.Add(
                new Rule(network, row.ClientId, index._groups.GetValueOrDefault(row.ClientGroupId))
            );
        }
        return index;
    }

    internal ForwarderSet Find(DnsQueryContext context, DnsClientInfo client)
    {
        bool matched = false;
        if (client is { IsDisabled: false })
        {
            if (_clients.TryGetValue(client.ClientId, out ForwarderSet direct))
                return direct;
            if (client.ClientGroupId is Guid group && _enabledGroups.Contains(group))
            {
                if (_groups.TryGetValue(group, out ForwarderSet assigned))
                    return assigned;
                matched = true;
            }
        }

        foreach (Rule rule in _rules)
        {
            if (
                (
                    context.RemoteAddress is not null
                    && rule.Network?.Contains(context.RemoteAddress) == true
                )
                || (
                    !string.IsNullOrWhiteSpace(rule.Label)
                    && string.Equals(
                        rule.Label,
                        context.ClientId,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
            )
            {
                if (rule.Set is not null)
                    return rule.Set;
                matched = true;
            }
        }
        return matched ? null : _defaultGroup;
    }
}
