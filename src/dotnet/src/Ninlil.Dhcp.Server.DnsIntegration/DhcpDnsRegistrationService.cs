using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Ninlil.Dhcp.Data.Abstractions.Entity;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dhcp.Data.Abstractions.Repository;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Journal;

// Define our namespace.
namespace Ninlil.Dhcp.Server.DnsIntegration;

/// <summary>
///     This class registers DHCP clients in DNS. When a lease is granted it adds an A record (AAAA
///     for a DHCPv6 lease) for the client's host name and leased address in the zone named by the
///     scope's <see cref="DhcpScopeEntity.DnsZoneId" />; when the lease is released or expires it
///     removes the record. <see cref="DhcpLeaseDnsRegistrationEventSubscriber" /> calls it for each
///     <c>DhcpLeaseChangedEvent</c>. Writes go through <see cref="IZoneUpdateService" />, like every
///     other feature that changes zone content, and only records marked
///     <see cref="RecordEntity.ManagedByFeature" /> = <see cref="RecordManagedByFeatureEnum.Dhcp" />
///     are removed or replaced, as <see cref="Ninlil.Dns.Server.Authoritative.Ptr.PtrSyncService" /> and
///     <c>CaaRecordReconciliationService</c> do for theirs. A client's name replaces another DHCP
///     client's record of the same name only when no active lease still holds that record's address.
///     Any record DHCP does not manage also makes its name unavailable. The scope's policy either
///     refuses and logs the conflict or tries a stable suffixed name with the same checks. A switch
///     back to Refuse leaves suffixed records in place until their leases' next events.
///     <para>
///         <b>PTR records.</b> Only the forward record is written here.
///         <see cref="IZoneUpdateService.ApplyChangesAsync" /> publishes a <c>DnsZoneChangedEvent</c>,
///         and <c>PtrSyncEventSubscriber</c> reconciles the PTR records for zones with PTR
///         management on, so no separate PTR write is needed.
///     </para>
///     <para>
///         <b>No caching.</b> The scope and zone are read for every lease event. Lease events are
///         rare compared with queries, and a fresh read picks up a changed
///         <see cref="DhcpScopeEntity.DnsZoneId" /> at once.
///     </para>
/// </summary>
/// <param name="leaseRepository">The repository the lease named by the event is read from.</param>
/// <param name="scopeRepository">The repository the lease's scope is read from.</param>
/// <param name="zoneRepository">The repository the scope's DNS zone is read from.</param>
/// <param name="recordRepository">The repository the zone's managed records are read from.</param>
/// <param name="zoneUpdateService">The service every addition and removal is applied through.</param>
/// <param name="logger">The logger failed zone updates are recorded to.</param>
public class DhcpDnsRegistrationService(
    ILeaseRepository leaseRepository,
    IDhcpScopeRepository scopeRepository,
    IZoneRepository zoneRepository,
    IRecordRepository recordRepository,
    IZoneUpdateService zoneUpdateService,
    ILogger<DhcpDnsRegistrationService> logger
)
{
    /// <summary>
    ///     This constant contains the TTL, in seconds, of every A/AAAA record this service creates.
    ///     It is shorter than the 3600 seconds <c>PtrSyncService</c> and
    ///     <c>CaaRecordReconciliationService</c> use, because a client's address changes far more
    ///     often, and resolvers should not cache a departed client's address for long.
    /// </summary>
    private const uint DhcpRecordTimeToLiveSeconds = 300;

    /// <summary>
    ///     Handles a <c>DhcpLeaseChangedEvent</c> by reading the current lease. This keeps
    ///     DNS in sync even when events arrive late or out of order. An <see cref="LeaseStateEnum.Active" /> lease takes
    ///     the grant path; an <see cref="LeaseStateEnum.Expired" /> or
    ///     <see cref="LeaseStateEnum.Released" /> one (including a <c>declined:</c> quarantine
    ///     row) takes the removal path; an <see cref="LeaseStateEnum.Offered" /> or
    ///     <see cref="LeaseStateEnum.Reserved" /> one is skipped and its record left as it is. The
    ///     method does nothing when the scope has no <see cref="DhcpScopeEntity.DnsZoneId" />,
    ///     the zone is missing or not a Primary or CloudPrimary zone, the address does not parse,
    ///     or, for a grant, the lease has no usable host name. A grant whose owner name is
    ///     unavailable is refused (see <see cref="DhcpDnsRegistrationResult.WasRefused" />) when the
    ///     scope does not allow a suffix or no alternate name is available. The
    ///     removal path removes the managed record for the lease's address.
    /// </summary>
    /// <param name="leaseId">The identifier of the lease that changed.</param>
    /// <param name="changeKind">
    ///     What triggered this handling, for the log; the row's state decides what is done.
    /// </param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>What was done, or why nothing was done.</returns>
    public async Task<DhcpDnsRegistrationResult> HandleLeaseChangeAsync(
        Guid leaseId,
        DhcpLeaseChangeKindEnum changeKind,
        CancellationToken stoppingToken = default
    )
    {
        LeaseEntity lease = await leaseRepository.GetByIdAsync(leaseId, stoppingToken);

        if (lease is null)
            return DhcpDnsRegistrationResult.Skipped("The lease no longer exists.");

        // An offer or an administrator's reservation holds no client yet: whatever record exists
        // belongs to an earlier lease state and is left for that state's own event.
        if (lease.State is LeaseStateEnum.Offered or LeaseStateEnum.Reserved)
            return DhcpDnsRegistrationResult.Skipped(
                $"The lease is {lease.State}; its DNS record is left as it is."
            );

        DhcpScopeEntity scope = await scopeRepository.GetByIdAsync(lease.ScopeId, stoppingToken);

        (ZoneEntity zone, string skipReason) = await FindEligibleZoneAsync(
            scope,
            zoneRepository,
            stoppingToken
        );

        if (zone is null)
            return DhcpDnsRegistrationResult.Skipped(skipReason);

        DnsResourceRecordTypeEnum recordType =
            lease.ProtocolVersion == InternetProtocolVersionEnum.IPv6
                ? DnsResourceRecordTypeEnum.Aaaa
                : DnsResourceRecordTypeEnum.A;

        if (!IPAddress.TryParse(lease.IpAddress, out IPAddress leaseAddress))
            return DhcpDnsRegistrationResult.Skipped(
                $"The lease's own address ('{lease.IpAddress}') is not a valid IP address."
            );

        IReadOnlyList<RecordEntity> zoneRecords = await recordRepository.ListByZoneIdAsync(
            zone.Id,
            stoppingToken
        );
        List<RecordEntity> managedRecords =
        [
            .. zoneRecords.Where(record =>
                record.Type == recordType
                && record.ManagedByFeature == RecordManagedByFeatureEnum.Dhcp
            ),
        ];
        RecordEntity existingByAddress = managedRecords.FirstOrDefault(record =>
            AddressEquals(record, leaseAddress)
        );

        // The row decides, not changeKind: an event for an older state must not undo a newer one.
        if (lease.State is LeaseStateEnum.Expired or LeaseStateEnum.Released)
        {
            if (existingByAddress is null)
                return DhcpDnsRegistrationResult.Skipped(
                    "No matching managed record exists for this lease's address."
                );

            await ApplyAsync(zone.Id, [], [existingByAddress], stoppingToken);
            return DhcpDnsRegistrationResult.Removed(existingByAddress.Name);
        }

        // An Active lease from here on.
        string label = SanitizeHostNameLabel(lease.HostName);

        if (label is null)
            return DhcpDnsRegistrationResult.Skipped(
                "The lease carries no usable host name to register."
            );

        string ownerName = $"{label}.{zone.Name}";
        string alternateName =
            scope.HostNameConflictPolicy == DhcpHostNameConflictPolicyEnum.AppendSuffix
                ? GetSuffixedOwnerName(label, zone.Name, lease.ClientIdentifier)
                : null;

        // Prefer a lease's existing fallback so a renewal keeps the same name even if the plain
        // name frees up. Recheck both candidates against current records before using either.
        if (
            alternateName is not null
            && existingByAddress is not null
            && NormalizeName(existingByAddress.Name) == NormalizeName(alternateName)
        )
            (ownerName, alternateName) = (alternateName, ownerName);

        (List<RecordEntity> existingByName, string conflict) = await CheckOwnerNameAsync(
            ownerName,
            zoneRecords,
            managedRecords,
            existingByAddress,
            lease,
            stoppingToken
        );
        if (conflict is not null && alternateName is not null)
        {
            ownerName = alternateName;
            (existingByName, conflict) = await CheckOwnerNameAsync(
                ownerName,
                zoneRecords,
                managedRecords,
                existingByAddress,
                lease,
                stoppingToken
            );
        }
        if (conflict is not null)
            return await RefuseAsync(
                zone.Id,
                lease,
                label,
                ownerName,
                existingByAddress,
                conflict,
                stoppingToken
            );

        string normalizedOwnerName = NormalizeName(ownerName);

        if (
            existingByAddress is not null
            && existingByName.Count == 0
            && NormalizeName(existingByAddress.Name) == normalizedOwnerName
        )
            // Already correct: skip the write, which would publish a DnsZoneChangedEvent and
            // set off PtrSyncEventSubscriber and the other zone subscribers for nothing.
            return DhcpDnsRegistrationResult.Unchanged(ownerName);

        List<RecordEntity> recordsToRemove = [];
        if (existingByAddress is not null)
            recordsToRemove.Add(existingByAddress);
        recordsToRemove.AddRange(existingByName);

        RecordEntity newRecord = BuildRecord(zone.Id, ownerName, recordType, leaseAddress);
        await ApplyAsync(zone.Id, [newRecord], recordsToRemove, stoppingToken);

        return DhcpDnsRegistrationResult.Registered(ownerName);
    }

    private async Task<(List<RecordEntity> ManagedAtName, string Conflict)> CheckOwnerNameAsync(
        string ownerName,
        IReadOnlyList<RecordEntity> zoneRecords,
        List<RecordEntity> managedRecords,
        RecordEntity existingByAddress,
        LeaseEntity lease,
        CancellationToken stoppingToken
    )
    {
        string normalizedOwnerName = NormalizeName(ownerName);

        // Static data wins even when its type differs from the address record. A CNAME in
        // particular cannot share its owner with other data (RFC 1034 Section 3.6.2).
        var staticTypes = zoneRecords
            .Where(record =>
                record.ManagedByFeature != RecordManagedByFeatureEnum.Dhcp
                && NormalizeName(record.Name) == normalizedOwnerName
            )
            .Select(record => record.Type)
            .Distinct()
            .OrderBy(type => type)
            .ToArray();
        if (staticTypes.Length > 0)
            return ([], $"the name holds static records of type {string.Join(", ", staticTypes)}");

        List<RecordEntity> existingByName =
        [
            .. managedRecords.Where(record =>
                !ReferenceEquals(record, existingByAddress)
                && NormalizeName(record.Name) == normalizedOwnerName
            ),
        ];

        // An active lease keeps its name. Records left by inactive leases can be replaced.
        foreach (RecordEntity candidate in existingByName)
        {
            LeaseEntity holder = await FindLiveHolderAsync(candidate, lease, stoppingToken);
            if (holder is not null)
                return (
                    [],
                    $"the name is held by the active lease of client {holder.ClientIdentifier}"
                );
        }

        return (existingByName, null);
    }

    private static string GetSuffixedOwnerName(
        string label,
        string zoneName,
        string clientIdentifier
    )
    {
        const int suffixLength = 7;
        if (string.IsNullOrEmpty(clientIdentifier) || !DnsName.TryParse(zoneName, out DnsName zone))
            return null;

        // The sanitized label contains only ASCII. Reserve space for the hyphen, six hex digits
        // and the label's wire length octet within the limits in RFC 1035 Section 3.1.
        int maximumPrefixLength =
            Math.Min(DnsName.MaximumLabelLength, DnsName.MaximumWireLength - zone.WireLength - 1)
            - suffixLength;
        if (maximumPrefixLength < 1)
            return null;

        string prefix = label[..Math.Min(label.Length, maximumPrefixLength)];
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(clientIdentifier));
        return $"{prefix}-{Convert.ToHexStringLower(hash.AsSpan(0, 3))}.{zoneName}";
    }

    /// <summary>
    ///     This method refuses a host name: it removes the lease's previous registration at its
    ///     address, if any (the lease has no name it may use now), logs a Warning that names the
    ///     client, the host name, the owner name and the reason, and returns the refusal. The
    ///     Warning repeats on every renewal of a refused lease so the operator keeps seeing it.
    /// </summary>
    private async Task<DhcpDnsRegistrationResult> RefuseAsync(
        Guid zoneId,
        LeaseEntity lease,
        string label,
        string ownerName,
        RecordEntity existingByAddress,
        string reason,
        CancellationToken stoppingToken
    )
    {
        if (existingByAddress is not null)
            await ApplyAsync(zoneId, [], [existingByAddress], stoppingToken);

        logger.LogWarning(
            "DHCP->DNS registration refused for client {ClientIdentifier} with host name {HostName}: owner name {OwnerName} is unavailable because {Reason}.",
            lease.ClientIdentifier,
            label,
            ownerName,
            reason
        );

        return DhcpDnsRegistrationResult.Refused(ownerName, reason);
    }

    /// <summary>
    ///     This method finds the other client's lease that keeps a managed record alive: the
    ///     Active lease for the record's address, when it is not <paramref name="lease" /> and
    ///     has no expiry or an expiry in the future. It returns <see langword="null" /> for a
    ///     stale record, whose address no live lease holds.
    /// </summary>
    private async Task<LeaseEntity> FindLiveHolderAsync(
        RecordEntity record,
        LeaseEntity lease,
        CancellationToken stoppingToken
    )
    {
        IPAddress recordAddress = RecordEntityCodec.DecodeTypedData(record) switch
        {
            ARecordData a => a.Address,
            AaaaRecordData aaaa => aaaa.Address,
            _ => null,
        };

        if (recordAddress is null)
            return null;

        LeaseEntity holder = await leaseRepository.FindActiveByIpAddressAsync(
            recordAddress.ToString(),
            stoppingToken
        );

        if (holder is null || holder.Id == lease.Id)
            return null;

        return holder.LeaseExpiresAtUtc is null || holder.LeaseExpiresAtUtc > DateTimeOffset.UtcNow
            ? holder
            : null;
    }

    /// <summary>
    ///     This method finds the zone a scope's leases register in: the zone named by
    ///     <see cref="DhcpScopeEntity.DnsZoneId" />, when it exists and its type is eligible (see
    ///     <see cref="IsEligibleZoneType" />). <see cref="HandleLeaseChangeAsync" /> and
    ///     <see cref="DhcpDnsUpdatePolicy" /> both call it, so the policy the DHCPv6 Client FQDN
    ///     reply is built from and the registration that follows never disagree.
    /// </summary>
    /// <param name="scope">The scope, or <see langword="null" /> when it does not exist.</param>
    /// <param name="zoneRepository">The repository the zone is read from.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    /// <returns>The zone, or <see langword="null" /> with the reason there is none.</returns>
    internal static async Task<(ZoneEntity Zone, string SkipReason)> FindEligibleZoneAsync(
        DhcpScopeEntity scope,
        IZoneRepository zoneRepository,
        CancellationToken stoppingToken
    )
    {
        if (scope?.DnsZoneId is not { } dnsZoneId)
            return (
                null,
                "The lease's own scope has no DNS zone designated for DHCP->DNS integration."
            );

        ZoneEntity zone = await zoneRepository.GetByIdAsync(dnsZoneId, stoppingToken);

        if (zone is null)
            return (null, "The scope's own designated DNS zone no longer exists.");

        if (!IsEligibleZoneType(zone.Type))
            return (
                null,
                $"Zone type '{zone.Type}' is not eligible for DHCP->DNS integration -- only Primary/CloudPrimary zones are."
            );

        return (zone, null);
    }

    /// <summary>
    ///     This method reports whether records are registered in a zone of this type: only
    ///     <see cref="ZoneTypeEnum.Primary" /> and <see cref="ZoneTypeEnum.CloudPrimary" />, whose
    ///     content this server owns. It is a named method, like
    ///     <c>PtrSyncService.IsEligibleZoneType</c> and
    ///     <c>CaaRecordReconciliationService.IsEligibleZoneType</c>, so a new zone type is not
    ///     missed in an inline check.
    /// </summary>
    /// <param name="zoneType">The zone type to check.</param>
    /// <returns><see langword="true" /> if eligible, <see langword="false" /> otherwise.</returns>
    public static bool IsEligibleZoneType(ZoneTypeEnum zoneType) =>
        zoneType == ZoneTypeEnum.Primary || zoneType == ZoneTypeEnum.CloudPrimary;

    /// <summary>
    ///     This method applies record additions and removals through
    ///     <see cref="IZoneUpdateService" />. An <see cref="InvalidOperationException" />, expected
    ///     when the zone has no SOA record to advance, is logged at debug level and ignored, as in
    ///     <c>PtrSyncService</c>. Unlike PTR sync, nothing retries the change later: this service
    ///     runs only on lease events, so the record appears at the client's next grant.
    /// </summary>
    private async Task ApplyAsync(
        Guid zoneId,
        IReadOnlyList<RecordEntity> recordsToAdd,
        IReadOnlyList<RecordEntity> recordsToRemove,
        CancellationToken stoppingToken
    )
    {
        try
        {
            await zoneUpdateService.ApplyChangesAsync(
                zoneId,
                recordsToAdd,
                recordsToRemove,
                explicitNewSerial: null,
                stoppingToken
            );
        }
        catch (InvalidOperationException exception)
        {
            logger.LogDebug(
                exception,
                "Could not apply a DHCP->DNS registration change to zone {ZoneId} yet -- it may not have an SOA record to advance.",
                zoneId
            );
        }
    }

    /// <summary>
    ///     This method reports whether a stored A/AAAA record holds the lease's address; a record
    ///     whose data cannot be decoded never matches.
    /// </summary>
    private static bool AddressEquals(RecordEntity record, IPAddress leaseAddress) =>
        RecordEntityCodec.DecodeTypedData(record) switch
        {
            ARecordData a => a.Address.Equals(leaseAddress),
            AaaaRecordData aaaa => aaaa.Address.Equals(leaseAddress),
            _ => false,
        };

    /// <summary>
    ///     This method builds the A/AAAA record for a lease, marked as managed by DHCP.
    /// </summary>
    private static RecordEntity BuildRecord(
        Guid zoneId,
        string ownerName,
        DnsResourceRecordTypeEnum recordType,
        IPAddress address
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            ZoneId = zoneId,
            Name = ownerName,
            Type = recordType,
            Class = DnsClassEnum.Internet,
            TimeToLiveSeconds = DhcpRecordTimeToLiveSeconds,
            DataJson =
                recordType == DnsResourceRecordTypeEnum.Aaaa
                    ? Ninlil.Common.Serializer.JsonSerializer.Serialize(
                        typeof(AaaaRecordData),
                        new AaaaRecordData(address)
                    )
                    : Ninlil.Common.Serializer.JsonSerializer.Serialize(
                        typeof(ARecordData),
                        new ARecordData(address)
                    ),
            ManagedByFeature = RecordManagedByFeatureEnum.Dhcp,
            CreatedAtUtc = DateTimeOffset.UtcNow,
        };

    /// <summary>
    ///     This method normalizes an owner name for comparison that ignores case and a trailing
    ///     dot, like the helper of the same name in <c>PtrSyncService</c>.
    /// </summary>
    private static string NormalizeName(string name) => name.TrimEnd('.').ToLowerInvariant();

    /// <summary>
    ///     This method turns a client's free-form host name (the RFC 2132 Section 3.14 Host Name
    ///     option, or the first label of a DHCPv6 Client FQDN) into one DNS label: lower case,
    ///     characters outside <c>[a-z0-9-]</c> replaced by hyphens, outer hyphens trimmed, and cut
    ///     to the 63-octet label limit of RFC 1035 Section 3.1. It returns <see langword="null" />
    ///     when nothing usable is left (no name, blank, or only punctuation), and registration is
    ///     then skipped.
    /// </summary>
    private static string SanitizeHostNameLabel(string hostName)
    {
        if (string.IsNullOrWhiteSpace(hostName))
            return null;

        char[] characters = hostName
            .Trim()
            .ToLowerInvariant()
            .Select(character =>
                char.IsAsciiLetterOrDigit(character) || character == '-' ? character : '-'
            )
            .ToArray();

        string label = new string(characters).Trim('-');

        if (label.Length == 0)
            return null;

        if (label.Length > 63)
            label = label[..63].Trim('-');

        return label.Length == 0 ? null : label;
    }
}
