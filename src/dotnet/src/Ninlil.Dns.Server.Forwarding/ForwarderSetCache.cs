using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.ClientIdentity;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Forwarding.Caching;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding;

/// <summary>
///     This class holds the forwarder sets <see cref="ForwarderQueryResolver" /> chooses from, in
///     memory, so choosing one reads no database rows while the copy is fresh: the addresses of
///     every enabled <see cref="ZoneTypeEnum.Forwarder" /> and
///     <see cref="ZoneTypeEnum.SecondaryForwarder" /> zone by name, and the enabled global and scoped
///     <see cref="DnsForwarderEntity" /> list in order. It is one
///     <see cref="RefreshingSnapshot{T}" /> of a <see cref="ForwarderSetSnapshot" />, so the walk
///     from the queried name up to the root is a series of dictionary lookups.
///     <para>
///         <strong>Names.</strong> A zone name is stored as the operator typed it, with or without
///         a trailing dot and in any case. The snapshot keys zones by the parsed
///         <see cref="DnsName" />, which ignores case and has no trailing dot, so
///         <c>Corp.Example.</c> and <c>corp.example</c> are the same zone on every storage engine.
///     </para>
///     <para>
///         <strong>Expiry.</strong> The cache subscribes to <see cref="IEntityChangeNotifier" /> and
///         expires the snapshot when zones, forwarders, clients, groups or rules change. A row
///         added, renamed, disabled or removed through the API applies to the very next query in
///         this process. A change made elsewhere (another cluster node, a direct database edit)
///         shows after <see cref="SnapshotTimeToLive" />. A failed reload keeps the last good copy
///         and is logged; if the first load fails the copy is empty (nothing is forwarded) until
///         the next time-to-live expiry.
///     </para>
///     <para>
///         <strong>Storage.</strong> When a read replica is configured, a reload that only follows
///         the age of the copy reads the forwarder zones and forwarders from the replica
///         (<see cref="SnapshotLoadReasonEnum.TimeToLive" />). The first load and every reload after a
///         local change read the primary, so a change saved here is never lost to a replica that
///         has not received it yet (see <see cref="SnapshotLoadScopeExtension" />).
///     </para>
/// </summary>
public sealed class ForwarderSetCache : IDisposable
{
    /// <summary>
    ///     This field is how long a copy is used before a background refresh starts. It also
    ///     bounds how long a change made outside this process takes to apply.
    /// </summary>
    public static readonly TimeSpan SnapshotTimeToLive = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     This field is the in-memory copy of the forwarder sets.
    /// </summary>
    private readonly RefreshingSnapshot<ForwarderSetSnapshot> _snapshot;

    /// <summary>
    ///     This field holds the change-notification subscription, removed in <see cref="Dispose" />.
    /// </summary>
    private readonly IDisposable _subscription;

    private readonly IClientIdentityResolver _identity;
    private readonly DnsClientDirectory _directory;

    /// <summary>
    ///     This constructor builds the cache and subscribes it to zone and forwarder changes.
    /// </summary>
    /// <param name="scopeFactory">The factory used to reach the repositories, once per load.</param>
    /// <param name="notifier">The signal that tells this cache when zones or forwarders were saved.</param>
    /// <param name="logger">The logger load failures are recorded to.</param>
    /// <param name="timeProvider">The clock for the copy's age; the system clock when <see langword="null" />.</param>
    /// <param name="identity">Maps an address to a registered identifier when scope rules exist.</param>
    /// <param name="directory">Finds the registered client and its group.</param>
    public ForwarderSetCache(
        IServiceScopeFactory scopeFactory,
        IEntityChangeNotifier notifier,
        ILogger<ForwarderSetCache> logger,
        TimeProvider timeProvider = null,
        IClientIdentityResolver identity = null,
        DnsClientDirectory directory = null
    )
    {
        _identity = identity;
        _directory = directory;
        _snapshot = new RefreshingSnapshot<ForwarderSetSnapshot>(
            (reason, token) => LoadAsync(scopeFactory, reason, token),
            ForwarderSetSnapshot.Empty,
            SnapshotTimeToLive,
            timeProvider ?? TimeProvider.System,
            logger,
            "forwarder sets"
        );

        // The callback only marks the copy out of date; the next read reloads it.
        _subscription = notifier.Subscribe(
            [
                typeof(ZoneEntity),
                typeof(DnsForwarderEntity),
                typeof(DnsClientEntity),
                typeof(DnsClientGroupEntity),
                typeof(DnsClientGroupNetworkEntity),
            ],
            _ => _snapshot.Expire()
        );
    }

    /// <summary>
    ///     This method finds the forwarder set for a query. The first call waits for the first
    ///     load.
    /// </summary>
    /// <param name="queriedName">The name of the query's first question.</param>
    /// <param name="stoppingToken">The token used to stop waiting for a load.</param>
    /// <returns>
    ///     The closest enabled forwarder zone's set, or else the global set (empty when no
    ///     forwarder is enabled).
    /// </returns>
    public async ValueTask<ForwarderSet> FindAsync(
        DnsName queriedName,
        CancellationToken stoppingToken = default
    ) => (await _snapshot.GetAsync(stoppingToken)).Find(queriedName);

    /// <summary>
    ///     Select a single upstream set before any answer-cache or in-flight lookup. Zones and
    ///     installations without scoped rows incur no client lookup.
    /// </summary>
    internal async ValueTask<ForwarderSet> FindForClientAsync(
        DnsQueryContext context,
        CancellationToken stoppingToken
    )
    {
        ForwarderSetSnapshot snapshot = await _snapshot.GetAsync(stoppingToken);
        ForwarderSet basic = snapshot.Find(context.Request.Questions[0].Name);
        if (basic.ZoneName is not null || snapshot.Scopes is null)
            return basic;

        DnsClientInfo client = null;
        if (
            context.RemoteAddress is not null
            && _identity is not null
            && _directory is not null
            && await _identity.ResolveAsync(context.RemoteAddress, stoppingToken) is { } resolved
        )
            client = await _directory.FindAsync(
                resolved.ClientIdentifier,
                resolved.ProtocolVersion,
                stoppingToken
            );
        return snapshot.Scopes.Find(context, client) ?? basic;
    }

    /// <summary>
    ///     This method returns every definition string in the current copy: global, scoped and
    ///     conditional sets. The same set instance is returned until the copy is replaced, so a
    ///     caller can tell a change by reference.
    /// </summary>
    /// <param name="stoppingToken">The token used to stop waiting for a load.</param>
    /// <returns>The union of all definition strings.</returns>
    public async ValueTask<IReadOnlySet<string>> GetAllDefinitionsAsync(
        CancellationToken stoppingToken = default
    ) => (await _snapshot.GetAsync(stoppingToken)).AllDefinitions;

    /// <summary>
    ///     This method marks the copy out of date; the next read waits for a reload. Code that
    ///     changes zones or forwarders without a repository save calls it.
    /// </summary>
    public void Expire() => _snapshot.Expire();

    /// <summary>
    ///     This method removes the change-notification subscription.
    /// </summary>
    public void Dispose() => _subscription.Dispose();

    /// <summary>
    ///     This method reads the enabled forwarder zones and configured forwarders in a short-lived
    ///     scope and builds the snapshot.
    /// </summary>
    private static async Task<ForwarderSetSnapshot> LoadAsync(
        IServiceScopeFactory scopeFactory,
        SnapshotLoadReasonEnum reason,
        CancellationToken stoppingToken
    )
    {
        await using AsyncServiceScope scope = scopeFactory.CreateLoadScope(reason);
        IServiceProvider services = scope.ServiceProvider;

        IReadOnlyList<ZoneEntity> zones = await services
            .GetRequiredService<IZoneRepository>()
            .ListAsync(
                zone =>
                    (
                        zone.Type == ZoneTypeEnum.Forwarder
                        || zone.Type == ZoneTypeEnum.SecondaryForwarder
                    ) && !zone.IsDisabled,
                stoppingToken
            );
        IReadOnlyList<DnsForwarderEntity> rows = await services
            .GetRequiredService<IDnsForwarderRepository>()
            .ListEnabledOrderedAsync(stoppingToken);

        Dictionary<DnsName, ForwarderSet> byName = new(DnsNameComparer.Instance);

        // The earliest-created zone wins when two names differ only in case or trailing dot.
        foreach (ZoneEntity zone in zones.OrderBy(zone => zone.CreatedAtUtc))
        {
            if (zone.Name is null || zone.ForwarderAddresses is not { Count: > 0 })
                continue;

            // A stored name that is not a valid DNS name can never equal a queried name, so it
            // is left out.
            if (!DnsName.TryParse(zone.Name.Trim(), out DnsName zoneName))
                continue;

            byName.TryAdd(
                zoneName,
                new ForwarderSet([.. zone.ForwarderAddresses], zone.ValidateDnssec)
                {
                    ZoneName = zone.Name,
                }
            );
        }

        return new ForwarderSetSnapshot(
            byName,
            ForwarderSet.FromRows(
                rows.Where(row => row.ClientId is null && row.ClientGroupId is null)
            )
        )
        {
            Scopes = await ForwarderScopeIndex.LoadAsync(services, rows, stoppingToken),
        };
    }
}

/// <summary>
///     This record is one forwarder set: the definition strings to try, in order, and whether
///     DNSSEC validation may run for them.
/// </summary>
/// <param name="Definitions">The upstream definition strings, in the order they are tried.</param>
/// <param name="Validates">
///     Whether validation may run: a zone's <see cref="ZoneEntity.ValidateDnssec" />, always
///     <see langword="true" /> for global and scoped sets.
/// </param>
public sealed record ForwarderSet(IReadOnlyList<string> Definitions, bool Validates)
{
    /// <summary>
    ///     This property is the joined definition strings with the scope prefix, if any, as the cache
    ///     key holds them (see <see cref="ForwardedResponseCacheKey.JoinUpstreamSet" />), so a
    ///     query builds its key without joining strings. A set never changes after it is built.
    /// </summary>
    public string UpstreamKey { get; internal init; } =
        ForwardedResponseCacheKey.JoinUpstreamSet(Definitions);

    internal static ForwarderSet FromRows(IEnumerable<DnsForwarderEntity> rows, string scope = null)
    {
        Dictionary<string, string> names = new(StringComparer.Ordinal);
        List<string> definitions = [];
        foreach (DnsForwarderEntity row in rows)
        {
            definitions.Add(row.DefinitionString);
            if (!string.IsNullOrWhiteSpace(row.DefinitionString))
                names.TryAdd(row.DefinitionString.Trim(), row.Name);
        }

        ForwarderSet set = new(definitions, true) { NamesByDefinition = names };
        // Isolate answers and outstanding queries across scopes even with identical endpoints.
        return scope is null ? set : set with { UpstreamKey = $"{scope}\n{set.UpstreamKey}" };
    }

    internal string ZoneName { get; init; }

    internal IReadOnlyDictionary<string, string> NamesByDefinition { get; init; }

    /// <summary>
    ///     Returns the name of a configured forwarder, or the conditional zone's name
    ///     because its endpoints have no individual names. Endpoint definitions can contain
    ///     credentials and never serve as labels.
    /// </summary>
    internal string GetUpstreamName(string definition) =>
        ZoneName ?? NamesByDefinition?.GetValueOrDefault(definition);
}

/// <summary>
///     This class is one immutable copy of every forwarder set: the forwarder zones by name,
///     the scoped sets and the global set.
/// </summary>
/// <param name="Zones">
///     The enabled forwarder zones that have addresses, by parsed name. <see cref="DnsName" />
///     equality ignores ASCII case and a trailing dot is not part of a parsed name, so
///     <c>Corp.Example.</c> and <c>corp.example</c> are one key. The root zone is
///     <see cref="DnsName.Root" />.
/// </param>
/// <param name="Global">The enabled global forwarders in order.</param>
public sealed record ForwarderSetSnapshot(
    IReadOnlyDictionary<DnsName, ForwarderSet> Zones,
    ForwarderSet Global
)
{
    internal ForwarderScopeIndex Scopes { get; init; }

    /// <summary>
    ///     This field is the snapshot used before the first load succeeds: no forwarders.
    /// </summary>
    public static readonly ForwarderSetSnapshot Empty = new(
        new Dictionary<DnsName, ForwarderSet>(),
        new ForwarderSet([], true)
    );

    /// <summary>
    ///     This property is every definition string of the global, scoped and zone sets, built on
    ///     first use and kept for the life of this copy.
    /// </summary>
    public IReadOnlySet<string> AllDefinitions =>
        _allDefinitions ??= new HashSet<string>(
            Zones
                .Values.SelectMany(set => set.Definitions)
                .Concat(Global.Definitions)
                .Concat(Scopes?.Definitions ?? [])
        );

    /// <summary>
    ///     This field backs <see cref="AllDefinitions" />. Two threads may both build the set;
    ///     they build equal sets and one wins, which is harmless.
    /// </summary>
    private IReadOnlySet<string> _allDefinitions;

    /// <summary>
    ///     This method walks from the queried name up to the root and returns the first forwarder
    ///     zone found; otherwise the global set. The root zone (empty name) is checked last.
    /// </summary>
    /// <param name="queriedName">The name to find a set for.</param>
    public ForwarderSet Find(DnsName queriedName)
    {
        if (Zones.Count == 0)
            return Global;

        // A dictionary built with DnsNameComparer is probed with a label offset of the queried
        // name, which builds no DnsName per suffix. Any other dictionary (a snapshot built by
        // hand) takes the slower path, which gives the same answers.
        if (
            Zones is Dictionary<DnsName, ForwarderSet> dictionary
            && dictionary.TryGetAlternateLookup(
                out Dictionary<DnsName, ForwarderSet>.AlternateLookup<DnsNameSuffix> suffixes
            )
        )
        {
            for (int start = 0; start <= queriedName.Labels.Count; start++)
                if (
                    suffixes.TryGetValue(
                        new DnsNameSuffix(queriedName, start),
                        out ForwarderSet set
                    )
                )
                    return set;

            return Global;
        }

        for (int start = 0; start <= queriedName.Labels.Count; start++)
        {
            // Suffix shares the label arrays of queriedName instead of copying them, which is
            // safe because a DnsName and its labels are never changed after construction.
            if (Zones.TryGetValue(queriedName.Suffix(start), out ForwarderSet set))
                return set;
        }

        return Global;
    }
}
