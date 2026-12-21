using System.Net;
using System.Net.Sockets;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Server.Core.Hygiene;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles;

/// <summary>Supplies bare address names from the hosts table between DHCP registrations and the local domain.</summary>
public sealed class HostsFileHostNameSource(IHostsFileTableProvider tables) : ILocalHostNameSource
{
    /// <inheritdoc/>
    public int Order => LocalHostNameSourceOrder.HostsFiles;

    /// <inheritdoc/>
    public ValueTask<LocalHostNameAnswer> FindAsync(
        DnsName name,
        DnsResourceRecordTypeEnum type,
        IPAddress client,
        CancellationToken stoppingToken
    ) =>
        ValueTask.FromResult(
            name.Labels.Count == 1
                ? Lookup(tables.Current, name, type)
                : LocalHostNameAnswer.NotFound
        );

    internal static LocalHostNameAnswer Lookup(
        HostsFileTable table,
        DnsName name,
        DnsResourceRecordTypeEnum type
    )
    {
        if (type is not (DnsResourceRecordTypeEnum.A or DnsResourceRecordTypeEnum.Aaaa))
            return LocalHostNameAnswer.NotFound;
        var addresses = table.GetAddresses(name);
        if (addresses.Count == 0)
            return LocalHostNameAnswer.NotFound;
        AddressFamily family =
            type == DnsResourceRecordTypeEnum.A
                ? AddressFamily.InterNetwork
                : AddressFamily.InterNetworkV6;
        // RFC 2308 §2.2 permits NODATA without an SOA when the authority section has no NS records.
        List<DnsResourceRecord> records = [];
        foreach (IPAddress address in addresses)
            if (address.AddressFamily == family)
                records.Add(
                    new(
                        name,
                        type,
                        DnsClassEnum.Internet,
                        table.TimeToLiveSeconds,
                        address.GetAddressBytes()
                    )
                );
        return new(true, records);
    }
}
