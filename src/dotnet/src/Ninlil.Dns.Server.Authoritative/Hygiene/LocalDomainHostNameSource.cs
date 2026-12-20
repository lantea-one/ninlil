using System.Net;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Refresh;
using Ninlil.Dns.Server.Core.Hygiene;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Hygiene;

/// <summary>
///     Expands a bare query name with the configured local domain and answers from hosted records.
///     The local name guard consults this source after DHCP names and hosts files.
/// </summary>
/// <param name="zoneCache">The in-memory cache shared with the authoritative resolver.</param>
/// <param name="options">Live hygiene settings, including the configured local domain.</param>
/// <param name="expiryTracker">Prevents answers from expired secondary zones.</param>
public sealed class LocalDomainHostNameSource(
    AuthoritativeZoneCache zoneCache,
    IOptionsMonitor<DnsHygieneOptions> options,
    SecondaryZoneExpiryTracker expiryTracker
) : ILocalHostNameSource
{
    /// <inheritdoc />
    public int Order => LocalHostNameSourceOrder.LocalDomain;

    /// <summary>Reports whether this server serves the configured domain locally.</summary>
    public bool HasHostedZone(string localDomain) => FindLocalDomain(localDomain) is not null;

    /// <inheritdoc />
    public ValueTask<LocalHostNameAnswer> FindAsync(
        DnsName name,
        DnsResourceRecordTypeEnum type,
        IPAddress client,
        CancellationToken stoppingToken
    )
    {
        DnsName domain = FindLocalDomain(options.CurrentValue.LocalDomain);
        if (domain is null || name.Labels.Count != 1)
            return ValueTask.FromResult(LocalHostNameAnswer.NotFound);

        DnsName qualifiedName = LocalHostNameLookup.Qualify(name, domain);
        if (qualifiedName is null || FindHostedZone(qualifiedName) is not { } zone)
            return ValueTask.FromResult(LocalHostNameAnswer.NotFound);

        // RFC 4034 §3.1.8 includes the original owner in the signed data. A signature
        // from the qualified owner cannot accompany a synthesized bare name.
        IReadOnlyList<RecordEntity> matching =
            type == DnsResourceRecordTypeEnum.RrSig ? [] : zone.GetRecords(qualifiedName, type);
        if (matching.Count == 0 && type != DnsResourceRecordTypeEnum.Cname)
        {
            // The client can follow an alias directly. This lookup must stay inside the cache.
            matching = zone.GetRecords(qualifiedName, DnsResourceRecordTypeEnum.Cname);
        }

        if (matching.Count == 0 && !zone.NameExistsOrIsEmptyNonTerminal(qualifiedName))
            return ValueTask.FromResult(LocalHostNameAnswer.NotFound);

        return ValueTask.FromResult(
            new LocalHostNameAnswer(
                true,
                RecordEntityCodec.ToWireRecords(matching, name),
                DnsAnswerSourceEnum.Authoritative
            )
        );
    }

    private DnsName FindLocalDomain(string text) =>
        !string.IsNullOrWhiteSpace(text)
        && DnsName.TryParse(text.Trim(), out DnsName domain)
        && domain.Labels.Count > 0
        && FindHostedZone(domain) is not null
            ? domain
            : null;

    private CachedZone FindHostedZone(DnsName name)
    {
        CachedZone zone = zoneCache.FindZone(name);
        if (
            zone is null
            || zone.Zone.Type is ZoneTypeEnum.Forwarder or ZoneTypeEnum.SecondaryForwarder
        )
            return null;

        // The authoritative resolver refers a query below a cut and refuses to serve expired
        // secondary data. Neither kind of data should supply records for a bare name.
        return zone.FindEnclosingDelegation(name) is null && !expiryTracker.IsExpired(zone.Zone.Id)
            ? zone
            : null;
    }
}
