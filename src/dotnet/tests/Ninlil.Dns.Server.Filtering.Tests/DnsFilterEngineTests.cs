using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.ClientIdentity;
using Ninlil.Dns.Server.Core.Filtering;
using Ninlil.Dns.Server.Filtering.Tests.Fakes;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering.Tests;

/// <summary>
///     This class covers <see cref="DnsFilterEngine" />: which lists apply to a client (CIDR
///     groups, the default group, the client registry and direct assignments), domain, wildcard
///     and regex matching, allow/block precedence, client-source and response-IP lists, denied
///     responses, regex safety, and the live <see cref="DnsFilterOptions.Enable" /> switch. Each
///     test builds the engine over the in-memory repositories in a small service provider (see
///     <see cref="Fixture" />). Exceptions and CNAME cloaking are in the other part of this class.
/// </summary>
public partial class DnsFilterEngineTests
{
    /// <summary>
    ///     Builds a filter engine over in-memory repositories so tests can model group, client,
    ///     list, and entry changes.
    /// </summary>
    internal sealed class Fixture
    {
        /// <summary>
        ///     Stores the list definitions used for rule matching.
        /// </summary>
        public readonly InMemoryDnsFilterListRepository Lists = new();

        /// <summary>
        ///     Stores domain and network entries for the configured lists.
        /// </summary>
        public readonly InMemoryDnsFilterListEntryRepository Entries = new();

        /// <summary>
        ///     Holds the groups the engine can assign to a request.
        /// </summary>
        public readonly InMemoryDnsClientGroupRepository Groups = new();

        /// <summary>
        ///     Holds network selectors linking addresses to groups.
        /// </summary>
        public readonly InMemoryDnsClientGroupNetworkRepository Networks = new();

        /// <summary>
        ///     Holds list links for group-level filtering.
        /// </summary>
        public readonly InMemoryDnsClientGroupListAssignmentRepository Assignments = new();

        /// <summary>
        ///     Holds client identifiers and group membership for directory lookups.
        /// </summary>
        public readonly InMemoryDnsClientRepository Clients = new();

        /// <summary>
        ///     Maps observed client addresses to directory entries.
        /// </summary>
        public readonly InMemoryDnsClientAddressRepository ClientAddresses = new();

        /// <summary>
        ///     Stores direct client-to-list links so tests can distinguish them from group
        ///     assignments.
        /// </summary>
        public readonly InMemoryDnsClientListAssignmentRepository ClientListAssignments = new();

        /// <summary>
        ///     Controls schedule and cache time without wall-clock delays.
        /// </summary>
        public readonly ManualTimeProvider Clock = new();

        /// <summary>
        ///     Supplies mutable filter settings, with filtering enabled for the fixture.
        /// </summary>
        public readonly DnsFilterOptions Options = new() { Enable = true };

        /// <summary>
        ///     Opens dependency injection scopes backed by the in-memory repositories.
        /// </summary>
        public readonly IServiceScopeFactory ScopeFactory;

        /// <summary>
        ///     Evaluates requests against the fixture's options and repository data.
        /// </summary>
        public readonly DnsFilterEngine Engine;

        /// <summary>
        ///     Signals changes to warm configuration, directory, and list snapshots.
        /// </summary>
        public readonly EntityChangeNotifier Notifier = new();

        /// <summary>
        ///     Caches the group and list configuration assembled from the repositories.
        /// </summary>
        public readonly DnsFilterConfigurationCache Cache;

        /// <summary>
        ///     Resolves the client identifier and group used by filter decisions.
        /// </summary>
        public readonly DnsClientDirectory Directory;

        /// <param name="identityResolver">
        ///     The optional client identity resolver to build the engine with.
        ///     <see langword="null" /> (the default) leaves the client-registry path off.
        /// </param>
        /// <param name="registerClientRepositories">
        ///     Whether <see cref="Clients" /> and <see cref="ClientListAssignments" /> are registered
        ///     in the engine's service provider. <see langword="false" /> sets up a resolver
        ///     without the client repositories.
        /// </param>
        /// <param name="engineLogger">
        ///     The optional logger to build the engine with, so a test can see its warnings.
        ///     <see langword="null" /> (the default) discards them.
        /// </param>
        /// <summary>
        ///     Wires shared repositories and options into the filter engine and its caches.
        /// </summary>
        public Fixture(
            IClientIdentityResolver identityResolver = null,
            bool registerClientRepositories = true,
            ILogger<DnsFilterEngine> engineLogger = null
        )
        {
            ServiceCollection services = new();
            services.AddSingleton<Ninlil.Dns.Data.Abstractions.Repository.IDnsFilterListRepository>(
                Lists
            );
            services.AddSingleton<Ninlil.Dns.Data.Abstractions.Repository.IDnsFilterListEntryRepository>(
                Entries
            );
            services.AddSingleton<Ninlil.Dns.Data.Abstractions.Repository.IDnsClientGroupRepository>(
                Groups
            );
            services.AddSingleton<Ninlil.Dns.Data.Abstractions.Repository.IDnsClientGroupNetworkRepository>(
                Networks
            );
            services.AddSingleton<Ninlil.Dns.Data.Abstractions.Repository.IDnsClientGroupListAssignmentRepository>(
                Assignments
            );

            if (registerClientRepositories)
            {
                services.AddSingleton<Ninlil.Dns.Data.Abstractions.Repository.IDnsClientRepository>(
                    Clients
                );
                services.AddSingleton<Ninlil.Dns.Data.Abstractions.Repository.IDnsClientAddressRepository>(
                    ClientAddresses
                );
                services.AddSingleton<Ninlil.Dns.Data.Abstractions.Repository.IDnsClientListAssignmentRepository>(
                    ClientListAssignments
                );
            }

            ScopeFactory = services
                .BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>();
            Cache = new DnsFilterConfigurationCache(
                ScopeFactory,
                Notifier,
                NullLogger<DnsFilterConfigurationCache>.Instance
            );
            Directory = new DnsClientDirectory(
                ScopeFactory,
                Notifier,
                NullLogger<DnsClientDirectory>.Instance
            );
            Engine = new DnsFilterEngine(
                Cache,
                Options2(),
                engineLogger ?? NullLogger<DnsFilterEngine>.Instance,
                identityResolver,
                registerClientRepositories ? Directory : null,
                Clock
            );
        }

        /// <summary>
        ///     This method stands in for the committed save a real repository write ends with:
        ///     the in-memory repositories have no unit of work, so the fixture's setup helpers
        ///     tell the caches themselves that rows changed.
        /// </summary>
        public void Changed()
        {
            Cache.ExpireAll();
            Directory.Expire();
        }

        private StaticOptionsMonitor<DnsFilterOptions> Options2() => new(Options);

        /// <summary>
        ///     Adds a client group that can act as a fallback or be selected by a specific network.
        /// </summary>
        public DnsClientGroupEntity AddGroup(string name, bool isDefault)
        {
            DnsClientGroupEntity group = AddEntity(
                Groups.Items,
                new DnsClientGroupEntity
                {
                    Id = Guid.NewGuid(),
                    Name = name,
                    IsDefault = isDefault,
                }
            );
            Changed();
            return group;
        }

        /// <summary>
        ///     Associates an address range with the group used for filter evaluation.
        /// </summary>
        public void AddNetwork(Guid groupId, string cidr)
        {
            Networks.Items.Add(
                new DnsClientGroupNetworkEntity
                {
                    Id = Guid.NewGuid(),
                    ClientGroupId = groupId,
                    Cidr = cidr,
                }
            );
            Changed();
        }

        /// <summary>
        ///     Associates a client identifier selector with the group used for filter evaluation.
        /// </summary>
        public void AddClientIdNetwork(Guid groupId, string clientId)
        {
            Networks.Items.Add(
                new DnsClientGroupNetworkEntity
                {
                    Id = Guid.NewGuid(),
                    ClientGroupId = groupId,
                    ClientId = clientId,
                }
            );
            Changed();
        }

        /// <summary>
        ///     Creates a filter list and inserts the supplied patterns as entries.
        /// </summary>
        public DnsFilterListEntity AddList(
            string name,
            DnsFilterListKindEnum kind,
            DnsFilterListActionEnum action,
            params string[] values
        )
        {
            DnsFilterListEntity list = AddEntity(
                Lists.Items,
                new DnsFilterListEntity
                {
                    Id = Guid.NewGuid(),
                    Name = name,
                    Kind = kind,
                    Action = action,
                    Source = DnsFilterListSourceEnum.Local,
                }
            );

            foreach (string value in values)
                Entries.Items.Add(
                    new DnsFilterListEntryEntity
                    {
                        Id = Guid.NewGuid(),
                        ListId = list.Id,
                        Value = value,
                    }
                );

            Changed();
            return list;
        }

        /// <summary>
        ///     Creates a list containing an entry with the specified matching kind.
        /// </summary>
        public DnsFilterListEntity AddListWithKindedEntry(
            string name,
            DnsFilterListActionEnum action,
            DnsFilterEntryKindEnum entryKind,
            string value
        )
        {
            DnsFilterListEntity list = AddEntity(
                Lists.Items,
                new DnsFilterListEntity
                {
                    Id = Guid.NewGuid(),
                    Name = name,
                    Kind = DnsFilterListKindEnum.Domain,
                    Action = action,
                    Source = DnsFilterListSourceEnum.Local,
                }
            );

            Entries.Items.Add(
                new DnsFilterListEntryEntity
                {
                    Id = Guid.NewGuid(),
                    ListId = list.Id,
                    Value = value,
                    Kind = entryKind,
                }
            );

            Changed();
            return list;
        }

        /// <summary>
        ///     Links a list to a group so requests in that group see its rules.
        /// </summary>
        public void AssignListToGroup(Guid groupId, Guid listId)
        {
            Assignments.Items.Add(
                new DnsClientGroupListAssignmentEntity
                {
                    Id = Guid.NewGuid(),
                    ClientGroupId = groupId,
                    ListId = listId,
                }
            );
            Changed();
        }

        /// <summary>
        ///     Adds a client and any supplied address association for directory lookup.
        /// </summary>
        public DnsClientEntity AddClient(
            string clientIdentifier,
            Guid? clientGroupId = null,
            bool isDisabled = false
        )
        {
            DnsClientEntity client = AddEntity(
                Clients.Items,
                new DnsClientEntity
                {
                    Id = Guid.NewGuid(),
                    ClientGroupId = clientGroupId,
                    IsDisabled = isDisabled,
                }
            );
            Clients.Addresses.Add((clientIdentifier, InternetProtocolVersionEnum.IPv4, client.Id));
            ClientAddresses.Items.Add(
                new DnsClientAddressEntity
                {
                    Id = Guid.NewGuid(),
                    ClientId = client.Id,
                    ClientIdentifier = clientIdentifier,
                    ProtocolVersion = InternetProtocolVersionEnum.IPv4,
                }
            );
            Changed();
            return client;
        }

        /// <summary>
        ///     Attaches a list directly to a client independently of membership in a group.
        /// </summary>
        public void AssignListToClient(Guid clientId, Guid listId)
        {
            ClientListAssignments.Items.Add(
                new DnsClientListAssignmentEntity
                {
                    Id = Guid.NewGuid(),
                    ClientId = clientId,
                    ListId = listId,
                }
            );
            Changed();
        }

        private static T AddEntity<T>(List<T> collection, T entity)
        {
            collection.Add(entity);
            return entity;
        }
    }

    private static void AssertFilterMatch(
        DnsFilterDecision decision,
        DnsFilterMatchKindEnum kind,
        DnsFilterListEntity list,
        string rule
    )
    {
        Assert.True(decision.IsDenied);
        Assert.Equal(kind, decision.Kind);
        Assert.Equal(list.Id, decision.ListId);
        Assert.Equal(list.Name, decision.ListName);
        Assert.Equal(rule, decision.MatchedRule);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));
    }

    /// <summary>
    ///     Checks that a denial points back to the rule's stored text rather than the normalized
    ///     query name.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_DomainRuleReportsTheStoredSpelling()
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddList(
            "ads",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "Ads.Example.COM."
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        DnsFilterDecision decision = await fixture.Engine.EvaluateDomainAsync(
            DnsName.Parse("ads.example.com"),
            IPAddress.Parse("10.0.0.5")
        );

        AssertFilterMatch(
            decision,
            DnsFilterMatchKindEnum.DomainList,
            blockList,
            "Ads.Example.COM."
        );
    }

    /// <summary>
    ///     A later matching list must not replace the first block's identity or rule.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_TwoBlockListsMatch_ReportsFirstApplicableMatch()
    {
        Fixture fixture = new();
        DnsClientGroupEntity group = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity first = fixture.AddList(
            "Ads",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "ads.example"
        );
        DnsFilterListEntity second = fixture.AddList(
            "Tracking",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "x.ads.example"
        );
        fixture.AssignListToGroup(group.Id, first.Id);
        fixture.AssignListToGroup(group.Id, second.Id);

        DnsFilterDecision decision = await fixture.Engine.EvaluateDomainAsync(
            DnsName.Parse("x.ads.example"),
            IPAddress.Parse("10.0.0.5")
        );

        AssertFilterMatch(decision, DnsFilterMatchKindEnum.DomainList, first, "ads.example");
    }

    /// <summary>
    ///     Checks that matching a descendant reports the parent-domain rule that caused denial.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_SubdomainReportsTheMatchingDomainRule()
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddList(
            "Ads",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "ads.example"
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        DnsFilterDecision decision = await fixture.Engine.EvaluateDomainAsync(
            DnsName.Parse("x.ads.example"),
            IPAddress.Parse("10.0.0.5")
        );

        AssertFilterMatch(decision, DnsFilterMatchKindEnum.DomainList, blockList, "ads.example");
    }

    /// <summary>
    ///     Checks that an unmatched query returns the shared allowed decision.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_AllowsWhenNoListMatches()
    {
        Fixture fixture = new();
        fixture.AddGroup("default", isDefault: true);

        DnsFilterDecision decision = await fixture.Engine.EvaluateDomainAsync(
            DnsName.Parse("safe.example.com"),
            IPAddress.Parse("10.0.0.5")
        );

        Assert.Same(DnsFilterDecision.Allowed, decision);
    }

    /// <summary>
    ///     Checks that selected group membership supersedes fallback default lists for the request.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_ClientInExplicitGroupUsesThatGroupsListsNotDefaults()
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity defaultBlockList = fixture.AddList(
            "default-block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "blocked-in-default.example.com"
        );
        fixture.AssignListToGroup(defaultGroup.Id, defaultBlockList.Id);

        DnsClientGroupEntity kidsGroup = fixture.AddGroup("kids", isDefault: false);
        fixture.AddNetwork(kidsGroup.Id, "192.168.1.0/24");

        // The "kids" group has no lists, but since it matched, the default group's block list
        // must not apply.
        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision decision =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("blocked-in-default.example.com"),
                IPAddress.Parse("192.168.1.50")
            );

        Assert.False(decision.IsDenied);
    }

    /// <summary>
    ///     Pins the default precedence that permits a name when an allow list and block list both
    ///     match.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_AllowWinsByDefaultWhenBothListsMatch()
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddList(
            "block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "shared.example.com"
        );
        DnsFilterListEntity allowList = fixture.AddList(
            "allow",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Allow,
            "shared.example.com"
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);
        fixture.AssignListToGroup(defaultGroup.Id, allowList.Id);

        DnsFilterDecision decision = await fixture.Engine.EvaluateDomainAsync(
            DnsName.Parse("shared.example.com"),
            IPAddress.Parse("10.0.0.5")
        );

        Assert.Same(DnsFilterDecision.Allowed, decision);
    }

    /// <summary>
    ///     Checks that opting into BlockWins gives denial precedence when both lists match.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_BlockWinsWhenConfiguredAndBothListsMatch()
    {
        Fixture fixture = new();
        fixture.Options.Precedence = DnsFilterListPrecedenceEnum.BlockWins;
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddList(
            "block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "shared.example.com"
        );
        DnsFilterListEntity allowList = fixture.AddList(
            "allow",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Allow,
            "shared.example.com"
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);
        fixture.AssignListToGroup(defaultGroup.Id, allowList.Id);

        DnsFilterDecision decision = await fixture.Engine.EvaluateDomainAsync(
            DnsName.Parse("shared.example.com"),
            IPAddress.Parse("10.0.0.5")
        );

        AssertFilterMatch(
            decision,
            DnsFilterMatchKindEnum.DomainList,
            blockList,
            "shared.example.com"
        );
    }

    /// <summary>
    ///     Checks that a source-address denial identifies the client's matched address.
    /// </summary>
    [Fact]
    public async Task EvaluateClientAsync_BlockedClientReportsSourceAddress()
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddList(
            "banned-clients",
            DnsFilterListKindEnum.ClientSource,
            DnsFilterListActionEnum.Block,
            "203.0.113.0/24"
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        DnsFilterDecision decision = await fixture.Engine.EvaluateClientAsync(
            IPAddress.Parse("203.0.113.7")
        );

        AssertFilterMatch(decision, DnsFilterMatchKindEnum.ClientSource, blockList, "203.0.113.7");
    }

    /// <summary>
    ///     Checks that a response-address denial identifies the matching address in the answer.
    /// </summary>
    [Fact]
    public async Task EvaluateResponseAsync_BlockedResponseReportsTheAnswerAddress()
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddList(
            "malware-ips",
            DnsFilterListKindEnum.ResponseIp,
            DnsFilterListActionEnum.Block,
            "198.51.100.0/24"
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        DnsMessage response = new()
        {
            Answers =
            {
                new DnsResourceRecord(
                    DnsName.Parse("evil.example.com"),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet,
                    60,
                    IPAddress.Parse("198.51.100.23").GetAddressBytes()
                ),
            },
        };

        DnsFilterDecision decision = await fixture.Engine.EvaluateResponseAsync(
            response,
            IPAddress.Parse("10.0.0.5")
        );

        AssertFilterMatch(
            decision,
            DnsFilterMatchKindEnum.ResponseAddress,
            blockList,
            "198.51.100.23"
        );
    }

    /// <summary>
    ///     Checks that the default denial uses NXDOMAIN and sends no answer records.
    /// </summary>
    [Fact]
    public void BuildDeniedResponse_DefaultsToNxDomain()
    {
        Fixture fixture = new();
        DnsMessage request = new()
        {
            Id = 42,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse("blocked.example.com"),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
        };

        DnsMessage response = fixture.Engine.BuildDeniedResponse(request);

        Assert.Equal(DnsResponseCodeEnum.NxDomain, response.ResponseCode);
        Assert.Empty(response.Answers);
    }

    /// <summary>Negative replies let a resolver cache the configured denial for its TTL.</summary>
    [Theory]
    [InlineData(
        DnsFilterBlockResponseModeEnum.NxDomain,
        DnsResourceRecordTypeEnum.A,
        DnsResponseCodeEnum.NxDomain
    )]
    [InlineData(
        DnsFilterBlockResponseModeEnum.NoData,
        DnsResourceRecordTypeEnum.A,
        DnsResponseCodeEnum.NoError
    )]
    [InlineData(
        DnsFilterBlockResponseModeEnum.SinkholeAddress,
        DnsResourceRecordTypeEnum.MX,
        DnsResponseCodeEnum.NoError
    )]
    public void BuildDeniedResponse_NegativeAnswer_HasTheConfiguredSoa(
        DnsFilterBlockResponseModeEnum mode,
        DnsResourceRecordTypeEnum type,
        DnsResponseCodeEnum code
    )
    {
        Fixture fixture = new();
        fixture.Options.BlockResponseMode = mode;
        fixture.Options.SinkholeTimeToLiveSeconds = 37;
        DnsQuestion question = new(DnsName.Parse("blocked.example"), type, DnsClassEnum.Internet);
        DnsMessage response = fixture.Engine.BuildDeniedResponse(
            new DnsMessage { Questions = [question] }
        );

        Assert.Equal(code, response.ResponseCode);
        Assert.Empty(response.Answers);
        Assert.Null(response.Edns);
        DnsResourceRecord soa = Assert.Single(response.AuthorityRecords);
        Assert.Equal(question.Name, soa.Name);
        Assert.Equal(question.Class, soa.Class);
        Assert.Equal(DnsResourceRecordTypeEnum.Soa, soa.Type);
        Assert.Equal(37u, soa.TimeToLive);
        Assert.Equal(
            37u,
            Assert.IsType<SoaRecordData>(new SoaRecordDataCodec().Read(soa.Data)).MinimumTtlSeconds
        );
    }

    /// <summary>EDNS clients receive the public blocking reason for every denial mode.</summary>
    [Theory]
    [InlineData(DnsFilterBlockResponseModeEnum.NxDomain)]
    [InlineData(DnsFilterBlockResponseModeEnum.NoData)]
    [InlineData(DnsFilterBlockResponseModeEnum.SinkholeAddress)]
    [InlineData(DnsFilterBlockResponseModeEnum.Refused)]
    public void BuildDeniedResponse_EdnsQuery_ReturnsOnlyTheBlockedOption(
        DnsFilterBlockResponseModeEnum mode
    )
    {
        Fixture fixture = new();
        fixture.Options.BlockResponseMode = mode;
        DnsMessage response = fixture.Engine.BuildDeniedResponse(
            new DnsMessage
            {
                Questions =
                [
                    new DnsQuestion(
                        DnsName.Parse("blocked.example"),
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet
                    ),
                ],
                Edns = new DnsEdnsOptions(0, 4096, true, [new DnsEdnsOption(65000, [1])]),
            }
        );
        if (mode == DnsFilterBlockResponseModeEnum.Refused)
        {
            Assert.Equal(DnsResponseCodeEnum.Refused, response.ResponseCode);
            Assert.Empty(response.Answers);
            Assert.Empty(response.AuthorityRecords);
        }
        Assert.NotNull(response.Edns);
        Assert.True(response.Edns.DnssecOk);
        Assert.Equal(1232, response.Edns.RequestorPayloadSize);
        DnsEdnsOption error = Assert.Single(response.Edns.Options);
        Assert.Equal((ushort)EdnsOptionCodeEnum.ExtendedDnsError, error.Code);
        // RFC 8914 §2 puts the two-byte info-code before any optional text.
        Assert.Equal(new byte[] { 0, 15 }, error.Data);
    }

    /// <summary>
    ///     Checks that sinkhole mode returns a successful IPv4 response with the configured
    ///     address.
    /// </summary>
    [Fact]
    public void BuildDeniedResponse_ReturnsASinkholeRecordWhenConfigured()
    {
        Fixture fixture = new();
        fixture.Options.BlockResponseMode = DnsFilterBlockResponseModeEnum.SinkholeAddress;
        DnsMessage request = new()
        {
            Id = 42,
            Questions =
            {
                new DnsQuestion(
                    DnsName.Parse("blocked.example.com"),
                    DnsResourceRecordTypeEnum.A,
                    DnsClassEnum.Internet
                ),
            },
        };

        DnsMessage response = fixture.Engine.BuildDeniedResponse(request);

        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.Single(response.Answers);
        Assert.Equal(IPAddress.Parse("0.0.0.0"), new IPAddress(response.Answers[0].Data));
    }

    /// <summary>
    ///     Checks that a wildcard entry is interpreted as a glob when matching a domain.
    /// </summary>
    [Theory]
    [InlineData("ads.*.example.com", "ads.tracker.example.com", true)]
    [InlineData("ads.*.example.com", "ads.example.com", false)]
    [InlineData("ads.*.example.com", "safe.tracker.example.com", false)]
    [InlineData("ad?.example.com", "ads.example.com", true)]
    [InlineData("ad?.example.com", "adserver.example.com", false)]
    public async Task EvaluateDomainAsync_WildcardEntryMatchesGlobSyntax(
        string pattern,
        string queriedName,
        bool shouldBeDenied
    )
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddListWithKindedEntry(
            "wildcard-block",
            DnsFilterListActionEnum.Block,
            DnsFilterEntryKindEnum.Wildcard,
            pattern
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        DnsFilterDecision decision = await fixture.Engine.EvaluateDomainAsync(
            DnsName.Parse(queriedName),
            IPAddress.Parse("10.0.0.5")
        );

        if (shouldBeDenied)
            AssertFilterMatch(decision, DnsFilterMatchKindEnum.DomainList, blockList, pattern);
        else
            Assert.Same(DnsFilterDecision.Allowed, decision);
    }

    /// <summary>
    ///     Checks that a regex entry is evaluated using the .NET regular expression syntax.
    /// </summary>
    [Theory]
    [InlineData(@"^ads?\.example\.com$", "ad.example.com", true)]
    [InlineData(@"^ads?\.example\.com$", "ads.example.com", true)]
    [InlineData(@"^ads?\.example\.com$", "www.example.com", false)]
    [InlineData(@"tracker", "www.tracker.example.com", true)]
    [InlineData(@"tracker", "safe.example.com", false)]
    public async Task EvaluateDomainAsync_RegexEntryMatchesDotNetRegexSyntax(
        string pattern,
        string queriedName,
        bool shouldBeDenied
    )
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddListWithKindedEntry(
            "regex-block",
            DnsFilterListActionEnum.Block,
            DnsFilterEntryKindEnum.Regex,
            pattern
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        DnsFilterDecision decision = await fixture.Engine.EvaluateDomainAsync(
            DnsName.Parse(queriedName),
            IPAddress.Parse("10.0.0.5")
        );

        if (shouldBeDenied)
            AssertFilterMatch(decision, DnsFilterMatchKindEnum.DomainList, blockList, pattern);
        else
            Assert.Same(DnsFilterDecision.Allowed, decision);
    }

    /// <summary>
    ///     Checks that an invalid stored expression fails open for that entry instead of throwing.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_MalformedRegexEntryIsTreatedAsANonMatchNotAThrow()
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        // "(" is not a valid regex. FilterListEntriesController rejects it on write, but a row
        // written another way must still not make the engine throw.
        DnsFilterListEntity blockList = fixture.AddListWithKindedEntry(
            "malformed-regex-block",
            DnsFilterListActionEnum.Block,
            DnsFilterEntryKindEnum.Regex,
            "("
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision decision =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("anything.example.com"),
                IPAddress.Parse("10.0.0.5")
            );

        Assert.False(decision.IsDenied);
    }

    /// <summary>
    ///     Checks that the fallback regex matcher bounds evaluation time and does not produce a
    ///     denial on timeout.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_CatastrophicBacktrackingRegexTimesOutRatherThanHanging()
    {
        Fixture fixture = new();
        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        // (a+)+$ against a run of "a" with a non-matching tail is the textbook
        // catastrophic-backtracking regex: its run time grows exponentially with the input.
        DnsFilterListEntity blockList = fixture.AddListWithKindedEntry(
            "pathological-regex-block",
            DnsFilterListActionEnum.Block,
            DnsFilterEntryKindEnum.Regex,
            "^(a+)+$"
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        string pathologicalInput = new string('a', 40) + "b";

        Stopwatch stopwatch = Stopwatch.StartNew();
        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision decision =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse(pathologicalInput + ".example.com"),
                IPAddress.Parse("10.0.0.5")
            );
        stopwatch.Stop();

        // The time limit, not only the result, is what shows the match timeout is applied.
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            $"Expected the timeout-guarded match to give up quickly; it took {stopwatch.Elapsed}."
        );
        Assert.False(decision.IsDenied);
    }

    /// <summary>
    ///     This test checks that an engine built while <see cref="DnsFilterOptions.Enable" /> is
    ///     off starts denying, without being rebuilt, once the flag turns on, because it reads
    ///     <c>CurrentValue</c> on every call.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_WhenEnableFlipsLiveOnTheSharedOptionsObject_TheSameEngineInstanceStartsDenying()
    {
        Fixture fixture = new();
        fixture.Options.Enable = false;

        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddList(
            "ads",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "ads.example.com"
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        // A matching entry exists, so an allow here means "disabled", not "no match".
        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision before =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("ads.example.com"),
                IPAddress.Parse("10.0.0.5")
            );
        Assert.False(before.IsDenied);

        fixture.Options.Enable = true;

        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision after =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("ads.example.com"),
                IPAddress.Parse("10.0.0.5")
            );
        Assert.True(after.IsDenied);
    }

    /// <summary>
    ///     This test checks the client-registry way into a group: a query whose source address
    ///     resolves to a client with a <see cref="DnsClientEntity.ClientGroupId" /> gets that
    ///     group's lists even though no network row matches it.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_ClientResolvedToAGroupWithNoMatchingNetwork_UsesThatGroupsLists()
    {
        IPAddress clientAddress = IPAddress.Parse("10.0.0.42");
        FakeClientIdentityResolver resolver = new(
            clientAddress,
            new ClientIdentityResolution("aa:bb:cc:dd:ee:ff", InternetProtocolVersionEnum.IPv4)
        );
        Fixture fixture = new(resolver);

        fixture.AddGroup("default", isDefault: true);
        DnsClientGroupEntity kidsGroup = fixture.AddGroup("kids", isDefault: false);
        // No network row for "kids", so only the client registry can match it.
        DnsFilterListEntity kidsBlockList = fixture.AddList(
            "kids-block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "blocked-for-kids.example.com"
        );
        fixture.AssignListToGroup(kidsGroup.Id, kidsBlockList.Id);

        fixture.AddClient("aa:bb:cc:dd:ee:ff", clientGroupId: kidsGroup.Id);

        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision decision =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("blocked-for-kids.example.com"),
                clientAddress
            );

        Assert.True(decision.IsDenied);
    }

    /// <summary>
    ///     This test checks that a resolved client's direct <see cref="DnsClientListAssignmentEntity" />
    ///     rows are added to its group's lists: the group's block list and the client's own block
    ///     list each deny a query that only they match.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_ClientsOwnDirectListAssignmentIsUnionedWithItsGroupsLists()
    {
        IPAddress clientAddress = IPAddress.Parse("10.0.0.43");
        FakeClientIdentityResolver resolver = new(
            clientAddress,
            new ClientIdentityResolution("11:22:33:44:55:66", InternetProtocolVersionEnum.IPv4)
        );
        Fixture fixture = new(resolver);

        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity groupBlockList = fixture.AddList(
            "group-block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "blocked-by-group.example.com"
        );
        fixture.AssignListToGroup(defaultGroup.Id, groupBlockList.Id);

        DnsFilterListEntity clientBlockList = fixture.AddList(
            "client-block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "blocked-for-this-client-only.example.com"
        );
        DnsClientEntity client = fixture.AddClient("11:22:33:44:55:66");
        fixture.AssignListToClient(client.Id, clientBlockList.Id);

        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision viaGroup =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("blocked-by-group.example.com"),
                clientAddress
            );
        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision viaClient =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("blocked-for-this-client-only.example.com"),
                clientAddress
            );

        Assert.True(viaGroup.IsDenied);
        Assert.True(viaClient.IsDenied);
    }

    /// <summary>
    ///     This test checks that a disabled client contributes neither its group nor its direct
    ///     list assignments, either of which would otherwise deny this query.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_DisabledClientContributesNothing()
    {
        IPAddress clientAddress = IPAddress.Parse("10.0.0.44");
        FakeClientIdentityResolver resolver = new(
            clientAddress,
            new ClientIdentityResolution("de:ad:be:ef:00:01", InternetProtocolVersionEnum.IPv4)
        );
        Fixture fixture = new(resolver);

        fixture.AddGroup("default", isDefault: true);
        DnsClientGroupEntity kidsGroup = fixture.AddGroup("kids", isDefault: false);
        DnsFilterListEntity kidsBlockList = fixture.AddList(
            "kids-block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "blocked-for-kids.example.com"
        );
        fixture.AssignListToGroup(kidsGroup.Id, kidsBlockList.Id);

        DnsFilterListEntity clientBlockList = fixture.AddList(
            "client-block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "blocked-directly.example.com"
        );
        DnsClientEntity disabledClient = fixture.AddClient(
            "de:ad:be:ef:00:01",
            clientGroupId: kidsGroup.Id,
            isDisabled: true
        );
        fixture.AssignListToClient(disabledClient.Id, clientBlockList.Id);

        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision viaGroup =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("blocked-for-kids.example.com"),
                clientAddress
            );
        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision viaClient =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("blocked-directly.example.com"),
                clientAddress
            );

        Assert.False(viaGroup.IsDenied);
        Assert.False(viaClient.IsDenied);
    }

    /// <summary>
    ///     This test checks that a client in a <em>disabled</em> group contributes no group match,
    ///     but its direct list assignment still applies (unlike a disabled client, see
    ///     <see cref="EvaluateDomainAsync_DisabledClientContributesNothing" />).
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_ClientResolvedToADisabledGroupContributesNoGroupMatchButStillContributesItsOwnDirectAssignment()
    {
        IPAddress clientAddress = IPAddress.Parse("10.0.0.45");
        FakeClientIdentityResolver resolver = new(
            clientAddress,
            new ClientIdentityResolution("ca:fe:ba:be:00:02", InternetProtocolVersionEnum.IPv4)
        );
        Fixture fixture = new(resolver);

        fixture.AddGroup("default", isDefault: true);
        DnsClientGroupEntity disabledGroup = fixture.AddGroup("disabled-group", isDefault: false);
        disabledGroup.IsDisabled = true;
        fixture.Changed();
        DnsFilterListEntity groupBlockList = fixture.AddList(
            "group-block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "blocked-by-disabled-group.example.com"
        );
        fixture.AssignListToGroup(disabledGroup.Id, groupBlockList.Id);

        DnsFilterListEntity clientBlockList = fixture.AddList(
            "client-block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "blocked-directly.example.com"
        );
        DnsClientEntity client = fixture.AddClient(
            "ca:fe:ba:be:00:02",
            clientGroupId: disabledGroup.Id
        );
        fixture.AssignListToClient(client.Id, clientBlockList.Id);

        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision viaGroup =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("blocked-by-disabled-group.example.com"),
                clientAddress
            );
        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision viaClient =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("blocked-directly.example.com"),
                clientAddress
            );

        Assert.False(viaGroup.IsDenied);
        Assert.True(viaClient.IsDenied);
    }

    /// <summary>
    ///     This test checks that without an <see cref="IClientIdentityResolver" />, a registered
    ///     <see cref="DnsClientEntity" /> is never consulted: the client row would move the query
    ///     into a group whose allow list lets it through, but the default group's block list
    ///     decides.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_WithNoClientIdentityResolverWiredUp_ClientDerivedRegistryRowsAreNeverConsidered()
    {
        Fixture fixture = new(identityResolver: null);
        IPAddress clientAddress = IPAddress.Parse("10.0.0.46");

        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsClientGroupEntity kidsGroup = fixture.AddGroup("kids", isDefault: false);
        DnsFilterListEntity kidsAllowList = fixture.AddList(
            "kids-allow",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Allow,
            "shared.example.com"
        );
        fixture.AssignListToGroup(kidsGroup.Id, kidsAllowList.Id);
        DnsFilterListEntity defaultBlockList = fixture.AddList(
            "default-block",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "shared.example.com"
        );
        fixture.AssignListToGroup(defaultGroup.Id, defaultBlockList.Id);

        // With a resolver, this row would put the address in "kids" and its allow list would
        // win. Without one, the row must have no effect.
        fixture.AddClient("00:11:22:33:44:55", clientGroupId: kidsGroup.Id);

        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision decision =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("shared.example.com"),
                clientAddress
            );

        Assert.True(decision.IsDenied);
    }

    /// <summary>
    ///     This test checks that when a resolver resolves the address but neither
    ///     <c>IDnsClientRepository</c> nor <c>IDnsClientListAssignmentRepository</c> is
    ///     registered, the engine does not throw and falls back to network and default-group
    ///     matching.
    /// </summary>
    [Fact]
    public async Task EvaluateDomainAsync_WithClientRepositoriesAbsentFromDi_FallsBackToOrdinaryResolutionWithoutThrowing()
    {
        IPAddress clientAddress = IPAddress.Parse("10.0.0.47");
        FakeClientIdentityResolver resolver = new(
            clientAddress,
            new ClientIdentityResolution("ab:cd:ef:00:11:22", InternetProtocolVersionEnum.IPv4)
        );
        Fixture fixture = new(resolver, registerClientRepositories: false);

        DnsClientGroupEntity defaultGroup = fixture.AddGroup("default", isDefault: true);
        DnsFilterListEntity blockList = fixture.AddList(
            "ads",
            DnsFilterListKindEnum.Domain,
            DnsFilterListActionEnum.Block,
            "ads.example.com"
        );
        fixture.AssignListToGroup(defaultGroup.Id, blockList.Id);

        Ninlil.Dns.Server.Core.Filtering.DnsFilterDecision decision =
            await fixture.Engine.EvaluateDomainAsync(
                DnsName.Parse("ads.example.com"),
                clientAddress
            );

        Assert.True(decision.IsDenied);
    }
}
