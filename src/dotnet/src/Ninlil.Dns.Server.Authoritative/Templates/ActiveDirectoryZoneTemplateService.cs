using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Exceptions;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Authoritative.Cache;
using Ninlil.Dns.Server.Authoritative.Journal;
using Ninlil.Dns.Server.Authoritative.Options;
using Ninlil.Dns.Server.Core.Events;

// Define our namespace.
namespace Ninlil.Dns.Server.Authoritative.Templates;

/// <summary>Describes one domain controller and its static address records for the AD template.</summary>
public sealed record ActiveDirectoryController(string HostName, IReadOnlyList<string> Addresses);

/// <summary>
///     Creates the domain and forest locator zones for the zone template endpoint. Both
///     initial journals, the delegation and the optional static records commit together.
/// </summary>
public sealed class ActiveDirectoryZoneTemplateService(
    IZoneRepository zones,
    IRecordRepository records,
    IZoneChangeJournalRepository journals,
    IUnitOfWork unitOfWork,
    IZoneWriteTransactionFactory transactions,
    IZoneWriteSerializer serializer,
    IDnsServerEventPublisher events,
    IOptions<AuthoritativeServerOptions> options,
    TimeProvider clock
)
{
    // Provisioning has no existing zone ID to lock. Serialize the availability check
    // and commit together for concurrent template requests on this server.
    private static readonly Guid CreationLock = new("d18c48de-37b3-4893-a306-5860277f2e41");

    /// <summary>Provisions primary zones with GSS registration and Windows-style aging enabled.</summary>
    /// <exception cref="ValidationException">A name, realm or controller address is invalid.</exception>
    /// <exception cref="ConflictException">One or both zones already exist.</exception>
    /// <exception cref="NotSupportedException">The storage deployment cannot commit the pair atomically.</exception>
    public async Task<(Guid DomainZoneId, Guid MsdcsZoneId)> CreateAsync(
        string domain,
        string realm,
        IReadOnlyList<ActiveDirectoryController> domainControllers,
        bool addLocatorRecords,
        CancellationToken stoppingToken = default
    )
    {
        string parent = Host(domain);
        string child = "_msdcs." + parent;
        // The realm becomes a literal suffix in an authorization pattern. Never permit
        // untrusted pattern operators to widen the list of eligible principals.
        if (
            string.IsNullOrWhiteSpace(realm)
            || realm.Any(c =>
                char.IsControl(c) || char.IsWhiteSpace(c) || c is '*' or '@' or '\\' or '/'
            )
        )
            throw new ValidationException(
                "Specify a literal Kerberos realm without wildcards or whitespace."
            );
        if (addLocatorRecords && domainControllers is not { Count: > 0 })
            throw new ValidationException("Static locator records require a domain controller.");

        string advertised = Host(options.Value.HostnameString);
        DnsName server = Name(advertised.Contains('.') ? advertised : $"{advertised}.{parent}");
        DnsName mailbox = Name($"hostmaster.{parent}");
        ZoneEntity domainZone = NewZone(parent, realm);
        ZoneEntity locatorZone = NewZone(child, realm);
        List<RecordEntity> domainRecords = InitialRecords(domainZone, server, mailbox);
        List<RecordEntity> locatorRecords = InitialRecords(locatorZone, server, mailbox);
        domainRecords.Add(
            Record(
                domainZone,
                child,
                DnsResourceRecordTypeEnum.NS,
                server.ToUncompressedWireBytes()
            )
        );

        HashSet<string> targets = new(StringComparer.Ordinal);
        foreach (ActiveDirectoryController controller in domainControllers ?? [])
        {
            string host = Host(controller?.HostName);
            if (!host.EndsWith("." + parent, StringComparison.Ordinal) || !targets.Add(host))
                throw new ValidationException(
                    "Each controller must have a distinct hostname beneath the domain."
                );
            HashSet<IPAddress> addresses = [];
            foreach (string address in controller.Addresses ?? [])
            {
                if (
                    string.IsNullOrWhiteSpace(address)
                    || address.Contains('%')
                    || !IPAddress.TryParse(address, out IPAddress ip)
                )
                    throw new ValidationException(
                        "Supply IPv4 or IPv6 addresses for the domain controller."
                    );
                addresses.Add(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip);
            }
            if (!addLocatorRecords)
                continue;

            // RFC 2782 requires an address for each SRV target in the newly created zone.
            if (addresses.Count == 0)
                throw new ValidationException(
                    "Supply at least one address per controller when adding locator records."
                );
            DnsName target = Name(host);
            foreach (IPAddress ip in addresses)
                domainRecords.Add(
                    Record(
                        domainZone,
                        host,
                        ip.AddressFamily == AddressFamily.InterNetwork
                            ? DnsResourceRecordTypeEnum.A
                            : DnsResourceRecordTypeEnum.Aaaa,
                        ip.GetAddressBytes()
                    )
                );

            // MS-ADTS §6.3.2.3 supplies the service names. The forest-root template assumes
            // each specified controller offers the global catalog as well as the KDC.
            domainRecords.Add(Locator(domainZone, "_ldap._tcp", 389, target));
            domainRecords.Add(Locator(domainZone, "_kerberos._tcp", 88, target));
            domainRecords.Add(Locator(domainZone, "_kerberos._udp", 88, target));
            domainRecords.Add(Locator(domainZone, "_kpasswd._tcp", 464, target));
            domainRecords.Add(Locator(domainZone, "_kpasswd._udp", 464, target));
            domainRecords.Add(Locator(domainZone, "_gc._tcp", 3268, target));
            locatorRecords.Add(Locator(locatorZone, "_ldap._tcp.dc", 389, target));
        }

        using IDisposable creationLock = await serializer.AcquireAsync(CreationLock, stoppingToken);
        await using IUnitOfWorkTransaction transaction =
            await transactions.BeginCreationAsync(domainZone.Id, stoppingToken)
            ?? throw new NotSupportedException("The zone pair requires transactional storage.");
        await EnsureAvailableAsync(Name(parent), Name(child), stoppingToken);
        await zones.AddAsync(domainZone, stoppingToken);
        await zones.AddAsync(locatorZone, stoppingToken);
        await ZoneUpdateService.StageBootstrapAsync(
            domainZone,
            domainRecords,
            records,
            journals,
            stoppingToken
        );
        await ZoneUpdateService.StageBootstrapAsync(
            locatorZone,
            locatorRecords,
            records,
            journals,
            stoppingToken
        );
        await unitOfWork.SaveChangesAsync(stoppingToken);
        await transaction.CommitAsync(stoppingToken);

        foreach (ZoneEntity zone in new[] { domainZone, locatorZone })
            events.Publish(new DnsZoneChangedEvent(clock.GetUtcNow(), zone.Id, zone.Name));
        return (domainZone.Id, locatorZone.Id);
    }

    private async Task EnsureAvailableAsync(
        DnsName domain,
        DnsName child,
        CancellationToken stoppingToken
    )
    {
        // Existing zone names may use upper case, a terminal root dot or DNS presentation
        // escapes. Compare parsed names independently of the database's string collation.
        const int size = 128;
        for (int skip = 0; ; skip += size)
        {
            IReadOnlyList<ZoneEntity> page = await zones.SearchAsync(skip, size, stoppingToken);
            foreach (ZoneEntity zone in page)
                if (
                    DnsName.TryParse(zone.Name, out DnsName name)
                    && (name == domain || name == child)
                )
                    throw new ConflictException($"A zone named '{zone.Name}' already exists.");
            if (page.Count < size)
                return;
        }
    }

    private ZoneEntity NewZone(string name, string realm) =>
        new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            Type = ZoneTypeEnum.Primary,
            CreatedAtUtc = clock.GetUtcNow(),
            DynamicUpdateEnabled = true,
            GssUpdateEnabled = true,
            GssUpdatePrincipals = ["*@" + realm],
            AgingEnabled = true,
            AgingNoRefreshInterval = TimeSpan.FromDays(7),
            AgingRefreshInterval = TimeSpan.FromDays(7),
        };

    private static List<RecordEntity> InitialRecords(
        ZoneEntity zone,
        DnsName server,
        DnsName mailbox
    )
    {
        SoaRecordData soa = new(server, mailbox, 1, 3600, 900, 604800, 3600);
        RecordEntity first = Record(
            zone,
            zone.Name,
            DnsResourceRecordTypeEnum.Soa,
            new SoaRecordDataCodec().Write(soa)
        );
        return
        [
            first,
            Record(zone, zone.Name, DnsResourceRecordTypeEnum.NS, server.ToUncompressedWireBytes()),
        ];
    }

    private static RecordEntity Locator(
        ZoneEntity zone,
        string prefix,
        ushort port,
        DnsName target
    ) =>
        Record(
            zone,
            prefix + "." + zone.Name,
            DnsResourceRecordTypeEnum.Srv,
            new SrvRecordDataCodec().Write(new SrvRecordData(0, 100, port, target))
        );

    private static RecordEntity Record(
        ZoneEntity zone,
        string name,
        DnsResourceRecordTypeEnum type,
        byte[] data
    ) =>
        RecordEntityCodec.FromWireRecord(
            new DnsResourceRecord(Name(name), type, DnsClassEnum.Internet, 300, data),
            zone.Id
        );

    private static DnsName Name(string value) =>
        DnsName.TryParse(value, out DnsName name) && !name.IsRoot
            ? name
            : throw new ValidationException(
                "A zone or derived locator name exceeds DNS name limits."
            );

    private static string Host(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ValidationException("A DNS host or domain name is required.");
        string host = value.EndsWith('.') ? value[..^1] : value;
        if (
            host.Split('.')
                .Any(label =>
                    label.Length is 0 or > 63
                    || label[0] == '-'
                    || label[^1] == '-'
                    || label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')
                )
        )
            throw new ValidationException(
                "Use DNS host labels containing letters, digits and internal hyphens."
            );
        Name(host);
        return host.ToLowerInvariant();
    }
}
