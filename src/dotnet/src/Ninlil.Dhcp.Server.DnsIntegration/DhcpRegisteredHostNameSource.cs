using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Core.ClientIdentity;
using Ninlil.Dns.Server.Core.Hygiene;

// Define our namespace.
namespace Ninlil.Dhcp.Server.DnsIntegration;

/// <summary>
///     Answers single-label names from authoritative records registered by DHCP. The snapshot
///     holds scope metadata only, so releasing a lease changes the answer as soon as its zone reloads.
/// </summary>
public sealed class DhcpRegisteredHostNameSource : ILocalHostNameSource, IDisposable
{
    private readonly AuthoritativeZoneCache zones;
    private readonly RefreshingSnapshot<ScopeZone[]> snapshot;
    private readonly IDisposable subscription;

    /// <summary>Subscribes the scope snapshot to DHCP scope and DNS zone changes.</summary>
    public DhcpRegisteredHostNameSource(
        IServiceScopeFactory scopeFactory,
        AuthoritativeZoneCache zones,
        IEntityChangeNotifier notifier,
        ILogger<DhcpRegisteredHostNameSource> logger,
        TimeProvider clock = null
    )
    {
        this.zones = zones;
        snapshot = new(
            (reason, stoppingToken) => LoadAsync(scopeFactory, reason, stoppingToken),
            [],
            TimeSpan.FromSeconds(60),
            clock ?? TimeProvider.System,
            logger,
            "DHCP registration zones"
        );
        subscription = notifier.Subscribe(
            [typeof(DhcpScopeEntity), typeof(ZoneEntity)],
            _ => snapshot.Expire()
        );
    }

    /// <inheritdoc />
    public int Order => LocalHostNameSourceOrder.DhcpRegisteredNames;

    /// <inheritdoc />
    public async ValueTask<LocalHostNameAnswer> FindAsync(
        DnsName name,
        DnsResourceRecordTypeEnum type,
        IPAddress client,
        CancellationToken stoppingToken
    )
    {
        ScopeZone[] candidates = await snapshot.GetAsync(stoppingToken);
        return Find(candidates, name, type, client);
    }

    /// <inheritdoc />
    public void Dispose() => subscription.Dispose();

    private LocalHostNameAnswer Find(
        ScopeZone[] candidates,
        DnsName name,
        DnsResourceRecordTypeEnum type,
        IPAddress client
    )
    {
        Span<byte> clientBytes = stackalloc byte[16];
        client.TryWriteBytes(clientBytes, out int length);

        // Candidates sort by zone name. The first pass prefers any scope containing the client
        // and the second gives the same deterministic order to all remaining zones.
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (ScopeZone candidate in candidates)
            {
                if (candidate.Contains(clientBytes[..length]) != (pass == 0))
                    continue;

                DnsName qualified = LocalHostNameLookup.Qualify(name, candidate.Name);
                if (qualified is null)
                    continue;

                CachedZone zone = zones.FindZone(qualified);
                // A child zone may cover this name. Only the scope's assigned zone may supply
                // its DHCP registrations.
                if (zone?.Zone.Id != candidate.Id)
                    continue;

                List<RecordEntity> matches = null;
                foreach (RecordEntity record in zone.GetRecords(qualified))
                {
                    if (
                        record.ManagedByFeature == RecordManagedByFeatureEnum.Dhcp
                        && record.Type
                            is DnsResourceRecordTypeEnum.A
                                or DnsResourceRecordTypeEnum.Aaaa
                    )
                        (matches ??= []).Add(record);
                }

                if (matches is null)
                    continue;

                List<DnsResourceRecord> answers = RecordEntityCodec.ToWireRecords(
                    [
                        .. matches.Where(record =>
                            record.Type == type || type == DnsResourceRecordTypeEnum.Any
                        ),
                    ],
                    name
                );
                return new LocalHostNameAnswer(true, answers, DnsAnswerSourceEnum.Authoritative);
            }
        }

        return LocalHostNameAnswer.NotFound;
    }

    private static async Task<ScopeZone[]> LoadAsync(
        IServiceScopeFactory scopeFactory,
        SnapshotLoadReasonEnum reason,
        CancellationToken stoppingToken
    )
    {
        await using AsyncServiceScope scope = scopeFactory.CreateLoadScope(reason);
        IReadOnlyList<DhcpScopeEntity> scopes = await scope
            .ServiceProvider.GetRequiredService<IDhcpScopeRepository>()
            .ListAsync(entity => entity.DnsZoneId.HasValue, stoppingToken);
        ILookup<Guid, DhcpScopeEntity> scopesByZone = scopes.ToLookup(entity =>
            entity.DnsZoneId.Value
        );
        Guid[] zoneIds = [.. scopesByZone.Select(group => group.Key)];
        if (zoneIds.Length == 0)
            return [];

        IReadOnlyList<ZoneEntity> configuredZones = await scope
            .ServiceProvider.GetRequiredService<IZoneRepository>()
            .ListAsync(zone => zoneIds.Contains(zone.Id) && !zone.IsDisabled, stoppingToken);

        List<ScopeZone> candidates = [];
        foreach (
            ZoneEntity zone in configuredZones.OrderBy(
                zone => zone.Name,
                StringComparer.OrdinalIgnoreCase
            )
        )
        {
            if (
                !DhcpDnsRegistrationService.IsEligibleZoneType(zone.Type)
                || !DnsName.TryParse(zone.Name, out DnsName name)
            )
                continue;

            ScopeRange[] ranges =
            [
                .. scopesByZone[zone.Id].Select(ParseRange).OfType<ScopeRange>(),
            ];
            candidates.Add(new ScopeZone(zone.Id, name, ranges));
        }
        return [.. candidates];
    }

    private static ScopeRange ParseRange(DhcpScopeEntity scope)
    {
        AddressFamily family =
            scope.ProtocolVersion == InternetProtocolVersionEnum.IPv4
                ? AddressFamily.InterNetwork
                : AddressFamily.InterNetworkV6;
        if (
            !IPAddress.TryParse(scope.RangeStartAddress, out IPAddress start)
            || !IPAddress.TryParse(scope.RangeEndAddress, out IPAddress end)
            || start.AddressFamily != family
            || end.AddressFamily != family
        )
            return null;

        return new ScopeRange(start.GetAddressBytes(), end.GetAddressBytes());
    }

    /// <summary>An eligible zone and the address ranges that prefer it.</summary>
    private sealed record ScopeZone(Guid Id, DnsName Name, ScopeRange[] Ranges)
    {
        /// <summary>Reports whether any attached DHCP scope holds the client's address.</summary>
        public bool Contains(ReadOnlySpan<byte> client)
        {
            foreach (ScopeRange range in Ranges)
                if (range.Contains(client))
                    return true;

            return false;
        }
    }

    /// <summary>Inclusive DHCP address bounds in network byte order.</summary>
    private sealed record ScopeRange(byte[] Start, byte[] End)
    {
        /// <summary>Compares addresses within a single IP family.</summary>
        public bool Contains(ReadOnlySpan<byte> client) =>
            client.Length == Start.Length
            && client.SequenceCompareTo(Start) >= 0
            && client.SequenceCompareTo(End) <= 0;
    }
}
