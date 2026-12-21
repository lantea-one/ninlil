using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dhcp.Common.Identity;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.ClientIdentity;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.ClientIdentity.Presence;

/// <summary>
///     This background service periodically drains <see cref="ClientPresenceTracker" /> and
///     persists every buffered sighting onto the known-client address it belongs to, advancing
///     that address's <see cref="DnsClientAddressEntity.LastSeenUtc" /> and its
///     <see cref="DnsClientAddressEntity.Address" /> when the sighting supplies a suitable IP.
///     <para>
///         Each kind of sighting is matched differently. An identity sighting matches the address
///         with the same identifier and protocol version. A hardware-address sighting matches every
///         address whose identifier embeds that MAC -- a plain MAC for an IPv4 identity, or a
///         DUID-LLT/DUID-LL for an IPv6 one (see <see cref="DhcpClientIdentifierLinkKeys" />) -- so
///         an IPv6 neighbor-table entry still marks a device registered only by its IPv4 MAC. A
///         source-address sighting is first resolved to an identity through
///         <see cref="IClientIdentityResolver" />, once per distinct address per flush rather than
///         once per query. The tracker caps that buffer at
///         <see cref="ClientPresenceTracker.MaxSourceAddressesPerFlush" /> addresses, so a flush
///         resolves a bounded number; when addresses were refused, the flush logs one warning
///         with the count. Discovery adds at most <see cref="MaxDiscoveredDevicesPerFlush" /> devices
///         per flush. Only DHCP identity and neighbor-table sightings that supply a MAC can create
///         devices.
///     </para>
///     <para>
///         Matching loads every stored address once per flush and only when there is something to
///         flush -- appropriate for this project's homelab scale of tens to hundreds of devices. A
///         sighting never moves <see cref="DnsClientAddressEntity.LastSeenUtc" /> backwards, and never
///         touches <see cref="AuditableEntityBase.UpdatedAtUtc" />, which records configuration
///         edits rather than observations. Presence-only saves suppress entity-change signals
///         (<see cref="EntityChangeSuppression" />). A discovery uses the ordinary signal so
///         <see cref="DnsClientDirectory" /> reloads.
///     </para>
///     <para>
///         On shutdown the sightings still buffered are flushed once: by the loop when it ran, and
///         by <see cref="StopAsync" /> when the host stopped before the loop started.
///     </para>
/// </summary>
/// <param name="tracker">The buffer sightings are drained from.</param>
/// <param name="scopeFactory">The factory each flush opens a new scope from.</param>
/// <param name="options">The live presence options (flush interval).</param>
/// <param name="logger">The logger flush failures are recorded to.</param>
public sealed class ClientPresenceFlushService(
    ClientPresenceTracker tracker,
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<ClientPresenceOptions> options,
    ILogger<ClientPresenceFlushService> logger
) : BackgroundService
{
    /// <summary>
    ///     This field lists every address family a hardware sighting can be keyed under.
    /// </summary>
    private static readonly AddressFamily[] SightingFamilies =
    [
        AddressFamily.InterNetwork,
        AddressFamily.InterNetworkV6,
        AddressFamily.Unspecified,
    ];

    /// <summary>Bounds the number of new devices persisted from one batch of sightings.</summary>
    private const int MaxDiscoveredDevicesPerFlush = 256;

    // A flush needs its own read-and-save window so two concurrent drains cannot both
    // register a device whose earlier sighting is in the other drain.
    private readonly SemaphoreSlim _flushGate = new(1, 1);

    /// <summary>
    ///     This field says whether the loop or the stop makes the final flush.
    ///     <see cref="ExecuteAsync" /> and <see cref="StopAsync" /> each try to move it away from
    ///     <see cref="NotStarted" /> with
    ///     <see cref="Interlocked.CompareExchange(ref int, int, int)" />, and only the winner
    ///     flushes at shutdown.
    /// </summary>
    private int _state = NotStarted;

    /// <summary>
    ///     This constant is <see cref="_state" /> before the loop or the stop has claimed the final
    ///     flush.
    /// </summary>
    private const int NotStarted = 0;

    /// <summary>
    ///     This constant is <see cref="_state" /> once <see cref="ExecuteAsync" /> owns the flush.
    /// </summary>
    private const int Running = 1;

    /// <summary>
    ///     This constant is <see cref="_state" /> once <see cref="StopAsync" /> made the final flush
    ///     because the loop never ran.
    /// </summary>
    private const int FlushedByStop = 2;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The host can cancel the stopping token before a thread-pool thread runs this method;
        // StopAsync then makes the final flush, and this call must not run a second one.
        if (Interlocked.CompareExchange(ref _state, Running, NotStarted) != NotStarted)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.CurrentValue.FlushInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                await FlushAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Unhandled exception while persisting client presence.");
            }
        }

        await FlushOnShutdownAsync();
    }

    /// <summary>
    ///     This method stops the service and, when the loop never started, persists the buffered
    ///     sightings, so a host that stops right after it started loses none.
    /// </summary>
    /// <param name="cancellationToken">The token that bounds the wait for the loop to end.</param>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        if (Interlocked.CompareExchange(ref _state, FlushedByStop, NotStarted) == NotStarted)
            await FlushOnShutdownAsync();
    }

    /// <summary>
    ///     This method persists whatever arrived since the last flush, on a fresh token because the
    ///     stopping one is already cancelled. A failure is logged, never thrown, so shutdown goes on.
    /// </summary>
    private async Task FlushOnShutdownAsync()
    {
        try
        {
            await FlushAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not persist client presence during shutdown.");
        }
    }

    /// <summary>Drains sightings, advances known addresses and registers newly seen hardware.</summary>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>The number of address rows written.</returns>
    public async Task<int> FlushAsync(CancellationToken stoppingToken = default)
    {
        await _flushGate.WaitAsync(stoppingToken);
        try
        {
            return await FlushOnceAsync(stoppingToken);
        }
        finally
        {
            _flushGate.Release();
        }
    }

    private async Task<int> FlushOnceAsync(CancellationToken stoppingToken)
    {
        ClientPresenceSnapshot snapshot = tracker.Drain();
        if (snapshot.DroppedSourceAddresses > 0)
            logger.LogWarning(
                "Client presence buffer was full: {DroppedCount} new source addresses were not recorded since the last flush (limit {Limit}). Possible spoofed-source flood.",
                snapshot.DroppedSourceAddresses,
                ClientPresenceTracker.MaxSourceAddressesPerFlush
            );

        if (snapshot.IsEmpty)
            return 0;

        // A fresh scope per flush, so every read observes every write committed since the last
        // one rather than a stale tracked instance from an earlier scope.
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;

        // Fold resolved source-address sightings into the identity sightings.
        Dictionary<(InternetProtocolVersionEnum, string), Sighting> identities = new(
            snapshot.Identities
        );
        IClientIdentityResolver resolver = services.GetService<IClientIdentityResolver>();
        if (resolver is not null)
        {
            foreach ((IPAddress address, Sighting sighting) in snapshot.SourceAddresses)
            {
                ClientIdentityResolution resolution = await resolver.ResolveAsync(
                    address,
                    stoppingToken
                );
                if (resolution is null || string.IsNullOrWhiteSpace(resolution.ClientIdentifier))
                    continue;

                (InternetProtocolVersionEnum, string) key = (
                    resolution.ProtocolVersion,
                    resolution.ClientIdentifier.Trim().ToLowerInvariant()
                );
                if (
                    !identities.TryGetValue(key, out Sighting existing)
                    || sighting.SeenAtUtc > existing.SeenAtUtc
                )
                    identities[key] = sighting;
            }
        }

        IDnsClientAddressRepository addressRepository =
            services.GetRequiredService<IDnsClientAddressRepository>();
        Dictionary<(string Mac, AddressFamily Family), Sighting> hardware = HardwareSightingsFrom(
            snapshot
        );
        bool allowDiscovery = options.CurrentValue.EnableDeviceDiscovery;
        HashSet<string> registeredMacs = new(StringComparer.Ordinal);
        int advanced = 0;

        IReadOnlyList<DnsClientAddressEntity> addresses = await addressRepository.ListAsync(
            stoppingToken: stoppingToken
        );
        // The console counts a device as online if any identity is recent. Capture its
        // newest sighting before updating any rows, including linked MAC and DUID rows.
        Dictionary<Guid, DateTimeOffset?> previous = addresses
            .GroupBy(row => row.ClientId)
            .ToDictionary(group => group.Key, group => group.Max(row => row.LastSeenUtc));
        Dictionary<Guid, DnsClientAddressEntity> latest = [];
        List<DnsClientAddressEntity> changed = [];
        List<IDnsServerEvent> events = [];
        foreach (DnsClientAddressEntity row in addresses)
        {
            // Gather every sighting that belongs to this address: its identity, plus any
            // hardware sighting (of either address family) of a MAC its identifier embeds.
            List<Sighting> candidates = [];

            if (
                row.ClientIdentifier is not null
                && identities.TryGetValue(
                    (row.ProtocolVersion, row.ClientIdentifier.Trim().ToLowerInvariant()),
                    out Sighting identitySighting
                )
            )
                candidates.Add(identitySighting);

            if (hardware.Count > 0)
                foreach (string key in LinkKeysFor(row.ClientIdentifier, row.ProtocolVersion))
                    if (key.StartsWith("mac:", StringComparison.Ordinal))
                    {
                        string mac = key[4..];
                        registeredMacs.Add(mac);
                        foreach (AddressFamily family in SightingFamilies)
                            if (hardware.TryGetValue((mac, family), out Sighting hardwareSighting))
                                candidates.Add(hardwareSighting);
                    }

            if (candidates.Count == 0)
                continue;

            // Presence advances to the newest sighting of any kind, and never moves backwards.
            Sighting newest = candidates.MaxBy(candidate => candidate.SeenAtUtc);
            if (row.LastSeenUtc is { } last && newest.SeenAtUtc <= last)
                continue;

            row.LastSeenUtc = newest.SeenAtUtc;

            AddressFamily identityFamily = FamilyOf(row.ProtocolVersion);
            Sighting addressSighting = NewestInFamily(candidates, identityFamily);

            // A discovered MAC can carry a descriptive IPv6 address. Refresh that fallback
            // until the device has an IPv4 address, which takes precedence for a MAC identity.
            if (
                addressSighting is null
                && identityFamily == AddressFamily.InterNetwork
                && IPAddress.TryParse(row.Address, out IPAddress recordedAddress)
                && recordedAddress.AddressFamily == AddressFamily.InterNetworkV6
            )
                addressSighting = NewestInFamily(candidates, AddressFamily.InterNetworkV6);

            if (addressSighting is not null)
            {
                string address = addressSighting.Address.ToString();
                if (!string.Equals(row.Address, address, StringComparison.Ordinal))
                    changed.Add(row);
                row.Address = address;
            }

            if (
                !latest.TryGetValue(row.ClientId, out DnsClientAddressEntity current)
                || current.LastSeenUtc < row.LastSeenUtc
            )
                latest[row.ClientId] = row;

            addressRepository.Update(row);
            advanced++;
        }

        if (advanced > 0)
            await CollectTransitionsAsync(
                services.GetRequiredService<IDnsClientRepository>(),
                previous,
                latest,
                changed,
                events,
                stoppingToken
            );

        int discovered = allowDiscovery
            ? await DiscoverAsync(
                services,
                addressRepository,
                hardware,
                registeredMacs,
                events,
                stoppingToken
            )
            : 0;

        if (advanced + discovered > 0)
        {
            // Established identities need no reload when only their sighting changed. New
            // identities must become visible to the directory after the save.
            using IDisposable quiet =
                discovered == 0
                    ? EntityChangeSuppression.Begin(typeof(DnsClientAddressEntity))
                    : null;
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync(stoppingToken);
        }

        // A rolled-back discovery or address edit must never reach the broker or a channel.
        if (events.Count != 0)
        {
            IDnsServerEventPublisher publisher =
                services.GetRequiredService<IDnsServerEventPublisher>();
            foreach (IDnsServerEvent domainEvent in events)
                publisher.Publish(domainEvent);
        }
        return advanced + discovered;
    }

    private async Task CollectTransitionsAsync(
        IDnsClientRepository clients,
        Dictionary<Guid, DateTimeOffset?> previous,
        Dictionary<Guid, DnsClientAddressEntity> latest,
        List<DnsClientAddressEntity> changed,
        List<IDnsServerEvent> events,
        CancellationToken stoppingToken
    )
    {
        ClientPresenceOptions settings = options.CurrentValue;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        // Measure the gap at sighting time so buffering cannot create a false return.
        // A first sighting has no offline state to return from. A delayed observation
        // already outside the window must not announce a device as online.
        DnsClientAddressEntity[] returned =
        [
            .. latest.Values.Where(row =>
                previous[row.ClientId] is { } last
                && !settings.IsOnline(last, row.LastSeenUtc.Value)
                && settings.IsOnline(row.LastSeenUtc, now)
            ),
        ];
        if (returned.Length == 0 && changed.Count == 0)
            return;

        Guid[] ids = [.. returned.Concat(changed).Select(row => row.ClientId).Distinct()];
        IReadOnlyList<DnsClientEntity> favorites = await clients.ListAsync(
            client => client.IsFavorite && ids.Contains(client.Id),
            stoppingToken
        );
        Dictionary<Guid, DnsClientEntity> byId = favorites.ToDictionary(client => client.Id);
        foreach (DnsClientAddressEntity row in returned)
            if (byId.TryGetValue(row.ClientId, out DnsClientEntity client))
                events.Add(
                    new ClientCameOnlineEvent(
                        row.LastSeenUtc.Value,
                        client.Id,
                        client.DisplayName,
                        row.ClientIdentifier,
                        row.Address
                    )
                );
        foreach (DnsClientAddressEntity row in changed)
            if (byId.TryGetValue(row.ClientId, out DnsClientEntity client))
                events.Add(
                    new ClientAddressChangedEvent(
                        row.LastSeenUtc.Value,
                        client.Id,
                        client.DisplayName,
                        row.ClientIdentifier,
                        row.Address
                    )
                );
    }

    private static Sighting NewestInFamily(List<Sighting> candidates, AddressFamily family) =>
        candidates
            .Where(candidate => candidate.Address?.AddressFamily == family)
            .MaxBy(candidate => candidate.SeenAtUtc);

    private async Task<int> DiscoverAsync(
        IServiceProvider services,
        IDnsClientAddressRepository addressRepository,
        Dictionary<(string Mac, AddressFamily Family), Sighting> hardware,
        HashSet<string> registeredMacs,
        List<IDnsServerEvent> events,
        CancellationToken stoppingToken
    )
    {
        IDnsClientRepository clients = services.GetRequiredService<IDnsClientRepository>();
        bool? hasBaseline = null;
        int created = 0;
        foreach (var sightings in hardware.GroupBy(entry => entry.Key.Mac, entry => entry.Value))
        {
            string mac = sightings.Key;
            if (registeredMacs.Contains(mac))
                continue;

            if (created == MaxDiscoveredDevicesPerFlush)
            {
                logger.LogWarning(
                    "Client discovery reached its limit of {Limit} new devices per flush. Further devices can register on a later sighting.",
                    MaxDiscoveredDevicesPerFlush
                );
                break;
            }

            DateTimeOffset firstSeen = sightings.Min(sighting => sighting.SeenAtUtc);
            DateTimeOffset lastSeen = sightings.Max(sighting => sighting.SeenAtUtc);
            // Prefer the IP from the identity's family. An IPv6-only device can still
            // have a descriptive address, since the MAC is what identifies it.
            string address = (
                hardware.GetValueOrDefault((mac, AddressFamily.InterNetwork))
                ?? hardware.GetValueOrDefault((mac, AddressFamily.InterNetworkV6))
            )?.Address?.ToString();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            DnsClientEntity client = new()
            {
                Id = Guid.NewGuid(),
                Origin = DnsClientOriginEnum.Discovered,
                IsAcknowledged = false,
                CreatedAtUtc = now,
            };

            // Read once, before adding the first discovery. All devices in the same
            // initial batch are silent, including after every discovered row is deleted.
            hasBaseline ??=
                await clients.CountAsync(
                    new DnsClientSearchCriteria(Origin: DnsClientOriginEnum.Discovered),
                    stoppingToken
                ) > 0;

            await clients.AddAsync(client, stoppingToken);
            DnsClientAddressEntity row = new()
            {
                Id = Guid.NewGuid(),
                ClientId = client.Id,
                ClientIdentifier = string.Join(
                    ':',
                    Enumerable.Range(0, 6).Select(index => mac.Substring(index * 2, 2))
                ),
                ProtocolVersion = InternetProtocolVersionEnum.IPv4,
                Address = address,
                FirstSeenUtc = firstSeen,
                LastSeenUtc = lastSeen,
                CreatedAtUtc = now,
            };
            await addressRepository.AddAsync(row, stoppingToken);
            if (hasBaseline.Value)
                events.Add(
                    new ClientDiscoveredEvent(
                        firstSeen,
                        client.Id,
                        client.DisplayName,
                        row.ClientIdentifier,
                        row.Address
                    )
                );
            created++;
        }

        return created;
    }

    private static Dictionary<(string Mac, AddressFamily Family), Sighting> HardwareSightingsFrom(
        ClientPresenceSnapshot snapshot
    )
    {
        Dictionary<(string Mac, AddressFamily Family), Sighting> hardware = new(
            snapshot.HardwareAddresses
        );

        // Use the original DHCP sightings, before source addresses are folded into
        // the exact-identity lookup. An address-only query is never a discovery signal.
        foreach (var (identity, sighting) in snapshot.Identities)
        foreach (string link in LinkKeysFor(identity.Item2, identity.Item1))
        {
            if (!link.StartsWith("mac:", StringComparison.Ordinal))
                continue;

            var key = (link[4..], sighting.Address?.AddressFamily ?? AddressFamily.Unspecified);
            if (
                !hardware.TryGetValue(key, out Sighting previous)
                || sighting.SeenAtUtc > previous.SeenAtUtc
            )
                hardware[key] = sighting;
        }

        return hardware;
    }

    private static IReadOnlySet<string> LinkKeysFor(
        string identifier,
        InternetProtocolVersionEnum version
    ) =>
        version == InternetProtocolVersionEnum.IPv6
            ? DhcpClientIdentifierLinkKeys.FromDhcpv6Identifier(identifier)
            : DhcpClientIdentifierLinkKeys.FromDhcpv4Identifier(identifier);

    /// <summary>
    ///     This method maps a protocol version onto its socket address family.
    /// </summary>
    private static AddressFamily FamilyOf(InternetProtocolVersionEnum protocolVersion) =>
        protocolVersion == InternetProtocolVersionEnum.IPv6
            ? AddressFamily.InterNetworkV6
            : AddressFamily.InterNetwork;
}
