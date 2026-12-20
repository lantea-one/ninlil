using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Server.Core.Filtering;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering.Tests;

/// <summary>Exercises a live pause and its expiry against in-memory lists using a manual clock.</summary>
public partial class DnsFilterEngineTests
{
    /// <summary>Each check resumes at the deadline using the same configuration and lists.</summary>
    [Theory]
    [InlineData("domain")]
    [InlineData("explanation")]
    [InlineData("response-ip")]
    [InlineData("cname")]
    [InlineData("client-source")]
    public async Task Pause_UntilDeadline_DelaysDomainAndResponseChecksOnly(string check)
    {
        Fixture fixture = FixtureBlocking("tracker.example");
        DnsClientGroupEntity group = Assert.Single(fixture.Groups.Items);
        foreach (
            DnsFilterListKindEnum kind in new[]
            {
                DnsFilterListKindEnum.ResponseIp,
                DnsFilterListKindEnum.ClientSource,
            }
        )
        {
            DnsFilterListEntity list = fixture.AddList(
                kind.ToString(),
                kind,
                DnsFilterListActionEnum.Block,
                "10.0.0.0/24"
            );
            fixture.AssignListToGroup(group.Id, list.Id);
        }

        DnsName name = DnsName.Parse("tracker.example");
        fixture.Options.PausedUntilUtc = fixture.Clock.GetUtcNow().AddTicks(1);

        async Task<bool> IsBlocked()
        {
            switch (check)
            {
                case "domain":
                    return (await fixture.Engine.EvaluateDomainAsync(name, DefaultClient)).IsDenied;
                case "explanation":
                    DnsDomainExplanation explanation = await fixture.Engine.ExplainDomainAsync(
                        name,
                        DefaultClient,
                        null,
                        false
                    );
                    Assert.Single(explanation.Matches);
                    Assert.Equal(explanation.FilteringEnabled, explanation.IsBlocked);
                    return explanation.IsBlocked;
                case "response-ip":
                    return (
                        await fixture.Engine.EvaluateResponseAsync(
                            CloakedAnswer(A("shop.example", DefaultClient.ToString())),
                            DefaultClient
                        )
                    ).IsDenied;
                case "cname":
                    return (
                        await fixture.Engine.EvaluateResponseAsync(
                            TwoStepChainTo("tracker.example"),
                            DefaultClient
                        )
                    ).IsDenied;
                case "client-source":
                    return (await fixture.Engine.EvaluateClientAsync(DefaultClient)).IsDenied;
                default:
                    throw new ArgumentOutOfRangeException(nameof(check));
            }
        }

        Assert.Equal(check == "client-source", await IsBlocked());
        fixture.Clock.Advance(TimeSpan.FromTicks(1));
        Assert.True(await IsBlocked());
    }
}
