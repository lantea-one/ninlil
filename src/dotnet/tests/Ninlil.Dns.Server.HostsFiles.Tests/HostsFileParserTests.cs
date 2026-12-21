using System.Net;
using Ninlil.Dns.Common.Wire;

// Define our namespace.
namespace Ninlil.Dns.Server.HostsFiles.Tests;

/// <summary>Exercises hosts syntax and limits with an in-memory text reader.</summary>
public sealed class HostsFileParserTests
{
    /// <summary>The first name and every alias map to the same address in file order.</summary>
    [Fact]
    public void Parse_ForALineWithAliases_ReturnsOneEntryPerName()
    {
        using StringReader reader = new("192.0.2.17 primary.test alias.test second");
        HostsFileParseResult result = HostsFileParser.Parse(reader, 10);

        IPAddress address = IPAddress.Parse("192.0.2.17");
        Assert.Equal(
            [
                new HostsFileEntry(address, DnsName.Parse("primary.test")),
                new HostsFileEntry(address, DnsName.Parse("alias.test")),
                new HostsFileEntry(address, DnsName.Parse("second")),
            ],
            result.Entries
        );
    }

    /// <summary>Comments and blank lines are ignored, and malformed lines each count once.</summary>
    [Fact]
    public void Parse_WithIpV6AndInvalidLines_KeepsOnlyValidNames()
    {
        using StringReader reader = new(
            """
            # A comment

            2001:db8::17 2host.test Alias.test.# trailing comment
            192.0.2.17 -bad.test bad_.test okay.test
            fe80::1%eth0 link-local.test
            192.0.2.17 # missing name
            127.1 legacy.test
            """
        );
        HostsFileParseResult result = HostsFileParser.Parse(reader, 10);

        Assert.Equal(4, result.InvalidLines);
        Assert.False(result.Truncated);
        Assert.Equal(
            ["2host.test.", "Alias.test.", "okay.test."],
            result.Entries.Select(entry => entry.Name.ToString())
        );
        Assert.Equal(IPAddress.Parse("2001:db8::17"), result.Entries[0].Address);
    }

    /// <summary>A line with many aliases cannot exceed the entry budget.</summary>
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(3, false)]
    public void Parse_WhenTheAliasCountReachesTheBudget_KeepsTheFirstEntries(
        int budget,
        bool truncated
    )
    {
        using StringReader reader = new("192.0.2.17 first second third # other words");
        HostsFileParseResult result = HostsFileParser.Parse(reader, budget);

        Assert.Equal(
            new[] { "first.", "second.", "third." }.Take(budget),
            result.Entries.Select(entry => entry.Name.ToString())
        );
        Assert.Equal(truncated, result.Truncated);
    }
}
