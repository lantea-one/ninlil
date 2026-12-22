using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Data.Abstractions.Entity;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering.Tests;

/// <summary>
///     This class covers <see cref="DnsFilterListIndex" /> against the rule it replaces: an
///     entry covers a name when the name equals it or ends with a dot followed by it. Every
///     pair of an entry and a name from a table of awkward values must agree with that rule, so
///     the hash lookup cannot change a decision. It also covers the exception set, the pattern
///     entries and the network-list lookup.
/// </summary>
public class DnsFilterListIndexTests
{
    private static readonly string[] Entries =
    [
        "example.com",
        "Example.COM.",
        "ads.example.com",
        "a.b.c.d.example.org",
        "ample.com",
        "com",
        "b..c",
        ".b",
        "x",
        "",
        "tracker.example.net.",
    ];

    private static readonly string[] Names =
    [
        "example.com",
        "www.example.com",
        "wwwexample.com",
        "ads.example.com",
        "deep.ads.example.com",
        "ample.com",
        "xample.com",
        "com",
        "org",
        "a.b.c.d.example.org",
        "z.a.b.c.d.example.org",
        "b.c.d.example.org",
        "a..b..c",
        "a..b",
        "x",
        "y.x",
        "xx",
        "",
        "tracker.example.net",
        "example.net",
    ];

    /// <summary>
    ///     This method is the comparison <see cref="DnsFilterListIndex" /> must agree with.
    /// </summary>
    private static bool Naive(string name, string entry)
    {
        string normalized = DnsFilterListIndex.NormalizeDomain(entry);

        return name == normalized || name.EndsWith("." + normalized, StringComparison.Ordinal);
    }

    private static DnsFilterListEntryEntity Entry(
        string value,
        bool isException = false,
        DnsFilterEntryKindEnum kind = DnsFilterEntryKindEnum.Domain
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            Value = value,
            IsException = isException,
            Kind = kind,
        };

    /// <summary>
    ///     Compares individual index matches with a parent-domain suffix rule over the test entries
    ///     and candidate names.
    /// </summary>
    [Fact]
    public void ContainsDomain_ForEveryEntryAndName_AgreesWithTheEndsWithRule()
    {
        foreach (string entry in Entries)
        {
            DnsFilterListIndex index = DnsFilterListIndex.Build(
                DnsFilterListKindEnum.Domain,
                [Entry(entry)]
            );

            foreach (string name in Names)
            {
                string normalizedName = DnsFilterListIndex.NormalizeDomain(name);

                Assert.True(
                    Naive(normalizedName, entry) == index.ContainsDomain(normalizedName, false),
                    $"entry '{entry}' and name '{name}' disagree"
                );
            }
        }
    }

    /// <summary>
    ///     Checks that bulk index construction agrees with the reference suffix check for every
    ///     candidate.
    /// </summary>
    [Fact]
    public void ContainsDomain_WithManyEntriesAtOnce_AgreesWithTheEndsWithRule()
    {
        DnsFilterListIndex index = DnsFilterListIndex.Build(
            DnsFilterListKindEnum.Domain,
            [.. Entries.Select(entry => Entry(entry))]
        );

        foreach (string name in Names)
        {
            string normalizedName = DnsFilterListIndex.NormalizeDomain(name);

            Assert.Equal(
                Entries.Any(entry => Naive(normalizedName, entry)),
                index.ContainsDomain(normalizedName, false)
            );
        }
    }

    /// <summary>
    ///     The suffix lookup returns the most specific stored spelling and leaves a miss
    ///     allocation-free even for a name with several labels.
    /// </summary>
    [Fact]
    public void TryMatchDomain_OverlappingRules_ReturnsClosestEntryWithoutAllocatingOnMiss()
    {
        DnsFilterListIndex index = DnsFilterListIndex.Build(
            DnsFilterListKindEnum.Domain,
            [Entry("example.com"), Entry("Ads.Example.com."), Entry("ads.example.com")]
        );

        Assert.True(index.TryMatchDomain("x.ads.example.com", false, out string rule));
        Assert.Equal("Ads.Example.com.", rule);
        Assert.False(index.TryMatchDomain("a.b.safe.test", false, out string missing));
        Assert.Null(missing);

        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1000; i++)
            index.TryMatchDomain("a.b.safe.test", false, out _);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>
    ///     Checks that exception names are searchable only through the exception index while
    ///     ordinary entries remain in the rule index.
    /// </summary>
    [Fact]
    public void ContainsDomain_ForAnExceptionEntry_IsFoundOnlyInTheExceptionSet()
    {
        DnsFilterListIndex index = DnsFilterListIndex.Build(
            DnsFilterListKindEnum.Domain,
            [Entry("example.com"), Entry("cdn.example.com", isException: true)]
        );

        Assert.True(index.ContainsDomain("a.example.com", false));
        Assert.False(index.ContainsDomain("a.example.com", true));
        Assert.True(index.ContainsDomain("img.cdn.example.com", true));
    }

    /// <summary>
    ///     Checks that wildcard and regex entries stay in the pattern collection with their
    ///     compiled matchers and exception flags.
    /// </summary>
    [Fact]
    public void Build_ForWildcardAndRegexEntries_KeepsThemOutOfTheHashSets()
    {
        DnsFilterListIndex index = DnsFilterListIndex.Build(
            DnsFilterListKindEnum.Domain,
            [
                Entry("*.ads.*", kind: DnsFilterEntryKindEnum.Wildcard),
                Entry("^x[0-9]+\\.test$", true, DnsFilterEntryKindEnum.Regex),
            ]
        );

        Assert.False(index.ContainsDomain("a.ads.b", false));
        Assert.Equal(2, index.Patterns.Count);
        Assert.Matches(index.Patterns[0].Compiled, "x.ads.y");
        Assert.Matches(index.Patterns[1].Compiled, "X12.TEST");
        Assert.False(index.Patterns[0].IsException);
        Assert.True(index.Patterns[1].IsException);
    }

    /// <summary>
    ///     Checks which expressions can use the linear matcher and that unsupported expressions
    ///     retain their fallback.
    /// </summary>
    [Fact]
    public void Build_ForPatternEntries_BuildsTheLinearRegexOnceAndRecordsTheFallback()
    {
        DnsFilterListIndex index = DnsFilterListIndex.Build(
            DnsFilterListKindEnum.Domain,
            [
                Entry("^(a+)+$", kind: DnsFilterEntryKindEnum.Regex),
                Entry(@"^(a)\1$", kind: DnsFilterEntryKindEnum.Regex),
            ]
        );

        DnsFilterPatternEntry linear = index.Patterns[0];
        DnsFilterPatternEntry fallback = index.Patterns[1];

        Assert.False(linear.UsesBacktrackingFallback);
        Assert.Same(linear.Linear.Regex, linear.MatchRegex);
        Assert.Same(linear.Linear.Regex, linear.Linear.Regex);
        Assert.True(fallback.UsesBacktrackingFallback);
        Assert.Same(fallback.Compiled, fallback.MatchRegex);
    }

    /// <summary>
    ///     Checks that rebuilding an index reuses compiled matchers only for unchanged entries.
    /// </summary>
    [Fact]
    public void Build_WithAPreviousIndex_ReusesTheCompiledPatternsOfUnchangedEntries()
    {
        DnsFilterListIndex first = DnsFilterListIndex.Build(
            DnsFilterListKindEnum.Domain,
            [Entry("*.ads.*", kind: DnsFilterEntryKindEnum.Wildcard)]
        );

        DnsFilterListIndex second = DnsFilterListIndex.Build(
            DnsFilterListKindEnum.Domain,
            [
                Entry("*.ads.*", kind: DnsFilterEntryKindEnum.Wildcard),
                Entry("(", kind: DnsFilterEntryKindEnum.Regex),
                Entry(" ", kind: DnsFilterEntryKindEnum.Regex),
            ],
            first
        );

        Assert.Same(first.Patterns[0].Compiled, second.Patterns[0].Compiled);
        Assert.Same(first.Patterns[0].Linear, second.Patterns[0].Linear);
        Assert.Null(second.Patterns[1].Compiled);
        Assert.Null(second.Patterns[1].Linear);
        Assert.Null(second.Patterns[2].Compiled);
    }

    /// <summary>
    ///     Checks that index lookup matches both a covered network address and a single-address
    ///     entry.
    /// </summary>
    [Fact]
    public void ContainsAddress_ForANetworkList_MatchesAnyEntry()
    {
        DnsFilterListIndex index = DnsFilterListIndex.Build(
            DnsFilterListKindEnum.ResponseIp,
            [Entry("10.0.0.0/8"), Entry("192.0.2.7")]
        );

        Assert.True(index.ContainsAddress(IPAddress.Parse("10.4.5.6")));
        Assert.True(index.ContainsAddress(IPAddress.Parse("192.0.2.7")));
        Assert.False(index.ContainsAddress(IPAddress.Parse("192.0.2.8")));
    }
}
