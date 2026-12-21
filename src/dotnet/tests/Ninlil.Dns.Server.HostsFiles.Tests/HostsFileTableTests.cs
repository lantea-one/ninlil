using System.Net;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles.Tests;

/// <summary>Checks that DNS lookups follow the hosts-file order and expose a stable snapshot.</summary>
public sealed class HostsFileTableTests
{
    /// <summary>Forward answers combine each distinct address and PTR follows input order.</summary>
    [Fact]
    public void Create_ForOverlappingFiles_CombinesAddressesAndKeepsTheFirstReverseName()
    {
        using StringReader first = new("192.0.2.1 first Foo.test foo.test");
        using StringReader second = new("2001:db8::1 foo.test\n192.0.2.1 second");
        HostsFileTable table = HostsFileTable.Create([
            .. HostsFileParser.Parse(first, 10).Entries,
            .. HostsFileParser.Parse(second, 10).Entries,
        ]);

        Assert.Equal(
            [IPAddress.Parse("192.0.2.1"), IPAddress.Parse("2001:db8::1")],
            table.GetAddresses(DnsName.Parse("FOO.TEST"))
        );
        Assert.Equal(DnsName.Parse("first"), table.GetFirstName(IPAddress.Parse("192.0.2.1")));
    }

    /// <summary>Expansion preserves bare forward answers and gives PTR the expanded name.</summary>
    [Fact]
    public void Create_WithAnExpansionDomain_ExpandsOnlyNamesWithoutADot()
    {
        using StringReader reader = new(
            "192.0.2.1 host\n192.0.2.2 root.\n192.0.2.3 elsewhere.test"
        );
        HostsFileTable table = HostsFileTable.Create(
            HostsFileParser.Parse(reader, 10).Entries,
            "local.test.",
            75
        );

        IPAddress address = IPAddress.Parse("192.0.2.1");
        DnsName expanded = DnsName.Parse("host.local.test");
        Assert.Equal(address, Assert.Single(table.GetAddresses(DnsName.Parse("host"))));
        Assert.Equal(address, Assert.Single(table.GetAddresses(expanded)));
        Assert.Equal(expanded, table.GetFirstName(address));
        Assert.Empty(table.GetAddresses(DnsName.Parse("root.local.test")));
        Assert.Empty(table.GetAddresses(DnsName.Parse("elsewhere.test.local.test")));
        Assert.Equal(75u, table.TimeToLiveSeconds);
    }

    /// <summary>Mutating the caller's address or a returned value cannot alter the snapshot.</summary>
    [Fact]
    public void Create_WhenCallersMutateTheirObjects_IsolatesTheTable()
    {
        IPAddress address = IPAddress.Parse("2001:db8::1");
        IPAddress addressKey = IPAddress.Parse("2001:db8::1");
        DnsName name = DnsName.Parse("host.test");
        DnsName nameKey = DnsName.Parse("host.test");
        HostsFileTable table = HostsFileTable.Create([new(address, name)]);

        address.ScopeId = 15;
        name.Labels[0][0] = (byte)'x';
        Assert.Single(table.GetAddresses(nameKey)).ScopeId = 17;
        table.GetFirstName(addressKey).Labels[0][0] = (byte)'x';

        Assert.Equal(addressKey, Assert.Single(table.GetAddresses(nameKey)));
        Assert.Equal(nameKey, table.GetFirstName(addressKey));
    }

    /// <summary>Keep input order independently for A and AAAA, even when one name exceeds a DNS frame.</summary>
    [Fact]
    public void Create_WithOversizedAddressSets_BoundsEachFamilyIndependently()
    {
        var name = DnsName.Parse("many.example");
        var entries = Enumerable
            .Range(0, 4001)
            .SelectMany(i =>
                new[]
                {
                    new HostsFileEntry(IPAddress.Parse($"192.0.{i / 256}.{i % 256}"), name),
                    new HostsFileEntry(IPAddress.Parse($"2001:db8::{i:x}"), name),
                }
            );
        var addresses = HostsFileTable.Create(entries).GetAddresses(name);
        Assert.Equal(6048, addresses.Count);
        Assert.Contains(IPAddress.Parse("2001:db8::7ff"), addresses);
        Assert.DoesNotContain(IPAddress.Parse("2001:db8::800"), addresses);
        Assert.Equal(IPAddress.Parse("192.0.15.159"), addresses[^1]);
    }
}
