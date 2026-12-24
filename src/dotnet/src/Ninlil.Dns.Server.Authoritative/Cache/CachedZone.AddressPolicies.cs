using System.Net;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Authoritative.Health;
using Type = Ninlil.Dns.Common.Enum.DnsResourceRecordTypeEnum;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Cache;

/// <summary>Holds local address pools separately from the zone's transferable records.</summary>
public sealed partial class CachedZone
{
    private readonly AddressPolicies policies;

    internal bool HasScopedAddresses => policies?.HasGroups == true;

    /// <summary>
    ///     Owner and ancestor sets are sparse overlays on the ordinary zone. A private owner cannot
    ///     change wildcard coverage or negative answers in another network (RFC 4592 §3.3.1).
    /// </summary>
    private sealed class AddressPolicies
    {
        private readonly Dictionary<(Guid? Group, DnsName Name, Type Type), AddressPool> pools = [];
        private readonly HashSet<(Guid? Group, DnsName Name)> names = [];

        internal bool HasGroups { get; }

        internal AddressPolicies(
            CachedZone zone,
            IReadOnlyList<RecordEntity> records,
            ILogger logger
        )
        {
            var groups = records
                .Where(record =>
                    record.HasAnswerPolicy()
                    && !record.IsDisabled
                    && record.Class == DnsClassEnum.Internet
                    && record.Type is Type.A or Type.Aaaa
                    && record.ManagedByFeature is null
                    && record.DynamicRefreshedUtc is null
                    && record.FailoverPriority is not (< 0 or > 65535)
                    && zone.IsServable(record, zone.Zone.Name, logger)
                )
                .GroupBy(record =>
                    (Group: record.ClientGroupId, Name: DnsName.Parse(record.Name), record.Type)
                );
            foreach (var group in groups)
            {
                (Guid? id, DnsName owner, Type type) = group.Key;
                HasGroups |= id.HasValue;
                IEnumerable<RecordEntity> rows = group;
                if (
                    id is null
                    && zone._recordsByName.TryGetValue(owner, out List<RecordEntity> ordinary)
                )
                    rows = rows.Concat(ordinary.Where(record => record.Type == type));
                pools.Add(group.Key, new AddressPool(rows));
                for (int i = 0; i <= owner.Labels.Count - zone.ApexName.Labels.Count; i++)
                    if (!names.Add((id, owner.Suffix(i))))
                        break;
            }
        }

        internal bool Exists(Guid? group, DnsName name) =>
            names.Contains((group, name)) || (group.HasValue && names.Contains((null, name)));

        internal AddressPool Find(Guid? group, DnsName name, Type type)
        {
            if (group.HasValue && pools.TryGetValue((group, name, type), out AddressPool scoped))
                return scoped;
            return pools.GetValueOrDefault((null, name, type));
        }
    }

    /// <summary>
    ///     Prepares each priority tier once. The plain tier sorts after every checked target.
    ///     Copies for the wire keep TTL limits out of the stored record and ordinary zone exports.
    /// </summary>
    private sealed class AddressPool
    {
        private readonly (int Priority, IPAddress Address, RecordEntity Record)[] candidates;

        internal AddressPool(IEnumerable<RecordEntity> rows)
        {
            RecordEntity[] ordered = rows.OrderBy(r => r.FailoverPriority ?? int.MaxValue)
                .ToArray();
            uint ttl = ordered.Min(r => r.TimeToLiveSeconds);
            if (ordered[0].FailoverPriority.HasValue)
                ttl = Math.Min(ttl, 30u);
            candidates = ordered
                .Select(r =>
                    (
                        r.FailoverPriority ?? int.MaxValue,
                        r.FailoverPriority is null
                            ? null
                            : RecordEntityCodec.DecodeTypedData(r) switch
                            {
                                ARecordData a => a.Address,
                                AaaaRecordData aaaa => aaaa.Address,
                                _ => throw new InvalidOperationException(
                                    "Only address records can have a failover priority."
                                ),
                            },
                        new RecordEntity
                        {
                            Name = r.Name,
                            Type = r.Type,
                            Class = r.Class,
                            TimeToLiveSeconds = ttl,
                            DataJson = r.DataJson,
                        }
                    )
                )
                .ToArray();
        }

        internal List<RecordEntity> Select(IRecordHealth health)
        {
            List<RecordEntity> answers = [];
            int best = int.MaxValue;
            foreach ((int priority, IPAddress address, RecordEntity record) in candidates)
            {
                if (priority > best)
                    break;
                if (address is not null && health?.IsHealthy(address) != true)
                    continue;
                best = priority;
                answers.Add(record);
            }
            return answers;
        }
    }

    /// <summary>
    ///     A query's network view. Only the authoritative resolver can request local answers.
    ///     Transfers, glue and host-name discovery continue to read the ordinary cache.
    /// </summary>
    internal readonly struct AnswerView(CachedZone zone, Guid? group, IRecordHealth health)
    {
        internal bool Exists(DnsName name) =>
            zone.NameExistsOrIsEmptyNonTerminal(name) || zone.policies?.Exists(group, name) == true;

        internal DnsName ClosestEncloser(DnsName name)
        {
            if (zone.policies is null)
                return zone.FindClosestEncloser(name);
            for (int i = 1; i < name.Labels.Count - zone.ApexName.Labels.Count; i++)
            {
                DnsName ancestor = name.Suffix(i);
                if (Exists(ancestor))
                    return ancestor;
            }
            return zone.ApexName;
        }

        /// <summary>
        ///     False means the selected pool has no available target. An empty successful lookup
        ///     permits ordinary wildcard and alias processing, whereas an outage must stop it.
        /// </summary>
        internal bool TryGetRecords(
            DnsName name,
            Type type,
            out IReadOnlyList<RecordEntity> records
        )
        {
            AddressPool pool = zone.policies?.Find(group, name, type);
            if (pool is null)
            {
                records = zone.GetRecords(name, type);
                return true;
            }
            List<RecordEntity> selected = pool.Select(health);
            records = selected.Count > 1 ? zone.Rotate(name, type, selected) : selected;
            return records.Count != 0;
        }
    }
}
