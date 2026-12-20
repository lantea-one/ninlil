using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Filtering;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering.Tests;

/// <summary>Compares filter explanations and live decisions against the same in-memory policy data.</summary>
public partial class DnsFilterEngineTests
{
    /// <summary>Reports both matches and applies the configured list precedence.</summary>
    [Theory]
    [InlineData(DnsFilterListPrecedenceEnum.AllowWins, false)]
    [InlineData(DnsFilterListPrecedenceEnum.BlockWins, true)]
    public async Task ExplainDomainAsync_WhenBothActionsMatch_ReportsMatchesAndVerdict(
        DnsFilterListPrecedenceEnum precedence,
        bool blocked
    )
    {
        Fixture fixture = new();
        fixture.Options.Precedence = precedence;
        const string domain = "shared.example.test";
        DnsFilterListEntity deny = AddDomainList(
            fixture,
            "Ads",
            DnsFilterListActionEnum.Block,
            domain
        );
        DnsFilterListEntity allow = AddDomainList(
            fixture,
            "Exceptions",
            DnsFilterListActionEnum.Allow,
            domain
        );
        DnsClientGroupEntity group = fixture.AddGroup("default", isDefault: true);
        fixture.AssignListToGroup(group.Id, deny.Id);
        fixture.AssignListToGroup(group.Id, allow.Id);
        DnsName name = DnsName.Parse(domain);
        IPAddress client = IPAddress.Loopback;

        DnsDomainExplanation explanation = await fixture.Engine.ExplainDomainAsync(
            name,
            client,
            null,
            false
        );
        Assert.True(explanation.FilteringEnabled);
        Assert.Equal(blocked, explanation.IsBlocked);
        Assert.Equal(2, explanation.Matches.Count);
        Assert.Contains(
            new DnsDomainListMatch(deny.Id, deny.Name, deny.Action, domain, false),
            explanation.Matches
        );
        Assert.Contains(
            new DnsDomainListMatch(allow.Id, allow.Name, allow.Action, domain, false),
            explanation.Matches
        );
        Assert.Equal(
            blocked,
            (await fixture.Engine.EvaluateDomainAsync(name, client)) != DnsFilterDecision.Allowed
        );
    }

    /// <summary>Retains the cancelled rule and leaves unrelated block lists effective.</summary>
    [Fact]
    public async Task ExplainDomainAsync_WithAnException_ReportsTheCancelledList()
    {
        Fixture fixture = new();
        const string domain = "shared.example.test";
        DnsFilterListEntity cancelled = AddDomainList(
            fixture,
            "Ads",
            DnsFilterListActionEnum.Block,
            "example.test"
        );
        DnsFilterListEntity deny = AddDomainList(
            fixture,
            "Malware",
            DnsFilterListActionEnum.Block,
            domain
        );
        fixture.Entries.Items.Add(
            new DnsFilterListEntryEntity
            {
                Id = Guid.NewGuid(),
                ListId = cancelled.Id,
                Value = domain,
                Kind = DnsFilterEntryKindEnum.Domain,
                IsException = true,
            }
        );
        fixture.Changed();

        DnsDomainExplanation explanation = await fixture.Engine.ExplainDomainAsync(
            DnsName.Parse(domain),
            null,
            null,
            true
        );
        Assert.True(explanation.IsBlocked);
        Assert.Equal(2, explanation.Matches.Count);
        Assert.Contains(
            new DnsDomainListMatch(
                cancelled.Id,
                cancelled.Name,
                cancelled.Action,
                "example.test",
                true
            ),
            explanation.Matches
        );
        Assert.Contains(
            new DnsDomainListMatch(deny.Id, deny.Name, deny.Action, domain, false),
            explanation.Matches
        );
    }

    /// <summary>All-lists mode inspects unassigned lists and only includes enabled domain lists.</summary>
    [Fact]
    public async Task ExplainDomainAsync_WithAllLists_ReportsOnlyEnabledDomainLists()
    {
        Fixture fixture = new();
        const string domain = "shared.example.test";
        DnsFilterListEntity deny = AddDomainList(
            fixture,
            "Ads",
            DnsFilterListActionEnum.Block,
            domain
        );
        AddDomainList(fixture, "Disabled", DnsFilterListActionEnum.Block, domain).IsDisabled = true;
        fixture.AddList(
            "Clients",
            DnsFilterListKindEnum.ClientSource,
            DnsFilterListActionEnum.Block,
            "127.0.0.1/32"
        );
        fixture.Changed();

        DnsName name = DnsName.Parse(domain);
        Assert.Empty((await fixture.Engine.ExplainDomainAsync(name, null, null, false)).Matches);
        Assert.Equal(
            deny.Id,
            Assert
                .Single((await fixture.Engine.ExplainDomainAsync(name, null, null, true)).Matches)
                .ListId
        );
    }

    /// <summary>Inspects configured matches while the live filtering switch allows the query.</summary>
    [Fact]
    public async Task ExplainDomainAsync_WithFilteringDisabled_ReportsMatchesWithoutBlocking()
    {
        Fixture fixture = new();
        fixture.Options.Enable = false;
        const string domain = "shared.example.test";
        DnsFilterListEntity deny = AddDomainList(
            fixture,
            "Ads",
            DnsFilterListActionEnum.Block,
            domain
        );

        DnsDomainExplanation explanation = await fixture.Engine.ExplainDomainAsync(
            DnsName.Parse(domain),
            null,
            null,
            true
        );
        Assert.False(explanation.FilteringEnabled);
        Assert.False(explanation.IsBlocked);
        Assert.Equal(deny.Id, Assert.Single(explanation.Matches).ListId);
    }

    /// <summary>Matches a DoH client ID without using the CIDR selector or identity resolver.</summary>
    [Fact]
    public async Task ExplainDomainAsync_WithOnlyClientId_UsesItsGroupAndGlobalLists()
    {
        Fixture fixture = new();
        const string domain = "shared.example.test";
        DnsFilterListEntity groupList = AddDomainList(
            fixture,
            "Ads",
            DnsFilterListActionEnum.Block,
            domain
        );
        DnsFilterListEntity globalList = AddDomainList(
            fixture,
            "Global",
            DnsFilterListActionEnum.Block,
            domain
        );
        globalList.AppliesToAllClients = true;
        DnsClientGroupEntity group = fixture.AddGroup("Child", isDefault: false);
        fixture.AddNetwork(group.Id, "192.0.2.0/24");
        fixture.AddClientIdNetwork(group.Id, "child");
        fixture.AssignListToGroup(group.Id, groupList.Id);

        DnsDomainExplanation explanation = await fixture.Engine.ExplainDomainAsync(
            DnsName.Parse(domain),
            null,
            "child",
            false
        );
        Assert.True(explanation.IsBlocked);
        Assert.Equal(2, explanation.Matches.Count);
        Assert.Contains(explanation.Matches, match => match.ListId == groupList.Id);
        Assert.Contains(explanation.Matches, match => match.ListId == globalList.Id);
    }

    private static DnsFilterListEntity AddDomainList(
        Fixture fixture,
        string name,
        DnsFilterListActionEnum action,
        string domain
    ) => fixture.AddList(name, DnsFilterListKindEnum.Domain, action, domain);
}
