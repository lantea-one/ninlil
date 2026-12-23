using System.Net;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Recursive.Caching;
using Ninlil.Dns.Server.Recursive.Resolution;
using Ninlil.Dns.Server.Recursive.Tests.Fakes;
using Ninlil.Dns.Server.Recursive.Tests.Support;
using Ninlil.Dns.Server.Recursive.Validation;

// Define our namespace.
namespace Ninlil.Dns.Server.Recursive.Tests;

/// <summary>
///     This class tests the Insecure domain list (negative trust anchors) through the recursive
///     path: the real <see cref="IterativeResolutionEngine" />, cache,
///     <see cref="DnssecValidator" /> and <see cref="RecursiveQueryResolver" /> over the
///     <see cref="SignedHierarchy" />, whose signed root proves that <c>internal</c> and
///     <c>lan</c> do not exist while a split-horizon referral still leads to the private
///     <c>corp.internal</c> and <c>corp.lan</c> servers. Validation is on, as by default.
/// </summary>
public sealed class RecursiveInsecureDomainsTests
{
    private const DnsResourceRecordTypeEnum A = DnsResourceRecordTypeEnum.A;

    /// <summary>
    ///     Builds a DNSSEC-validating resolver over a scripted split-horizon hierarchy with replaceable
    ///     options.
    /// </summary>
    private sealed class Environment
    {
        /// <summary>
        ///     Connects the resolver, policy and caches to the same options monitor.
        /// </summary>
        public Environment()
        {
            Clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
            Hierarchy = SignedHierarchy.CreateStandard(Clock);
            Options = CreateOptions();
            Monitor = new SwappableOptionsMonitor<RecursiveServerOptions>(Options);
            Cache = new RecursiveCache(Monitor, new RecordingEventPublisher(), Clock);
            Engine = new IterativeResolutionEngine(Cache, Hierarchy.Client, Monitor);
            Validator = new DnssecValidator(
                Engine,
                new FakeTrustAnchorStore(Hierarchy.Anchors),
                ValidatorTestHelpers.CreateTrustCache(Clock),
                Clock,
                insecureDomains: new InsecureDomainPolicy(Monitor)
            );
            Resolver = new RecursiveQueryResolver(Engine, Validator, Monitor);
        }

        /// <summary>Provides the fixed clock used by validation and both caches.</summary>
        public ManualTimeProvider Clock { get; }

        /// <summary>
        ///     Supplies signed public records and private referrals to the fake engine.
        /// </summary>
        public SignedHierarchy Hierarchy { get; }

        /// <summary>Exposes the current recursion and insecure-domain settings.</summary>
        public RecursiveServerOptions Options { get; private set; }

        /// <summary>Lets tests replace recursion options during a resolver's lifetime.</summary>
        public SwappableOptionsMonitor<RecursiveServerOptions> Monitor { get; }

        /// <summary>Caches iterative answers and delegation information for the fixture.</summary>
        public RecursiveCache Cache { get; }

        /// <summary>Walks DNS referrals through the scripted upstream.</summary>
        public IterativeResolutionEngine Engine { get; }

        /// <summary>
        ///     Checks answers using the configured trust anchors and insecure-domain policy.
        /// </summary>
        public DnssecValidator Validator { get; }

        /// <summary>Exposes the recursive entry point exercised by each query.</summary>
        public RecursiveQueryResolver Resolver { get; }

        private RecursiveServerOptions CreateOptions()
        {
            RecursiveServerOptions options = Hierarchy.CreateOptions();
            options.EnableRecursion = true;
            options.EnableDnssecValidation = true;

            return options;
        }

        /// <summary>
        ///     This method swaps in a new options object with exactly these Insecure domains.
        /// </summary>
        public void SetInsecureDomains(params string[] domains)
        {
            Options = CreateOptions();
            Options.UseCustomInsecureDomains = true;
            Options.InsecureDomains = [.. domains];
            Monitor.CurrentValue = Options;
        }

        /// <summary>
        ///     Sends an A query that requests DNSSEC records and returns the resolver's response.
        /// </summary>
        public async Task<DnsMessage> AskAsync(string name)
        {
            DnsMessage request = new()
            {
                RecursionDesired = true,
                Questions = [new DnsQuestion(DnsName.Parse(name), A, DnsClassEnum.Internet)],
                Edns = new DnsEdnsOptions(0, 1232, true, []),
            };

            DnsQueryResolution resolution = await Resolver.TryResolveAsync(
                new DnsQueryContext(
                    request,
                    DnsTransportProtocolEnum.Udp,
                    IPAddress.Parse("203.0.113.5"),
                    Clock.GetUtcNow()
                )
            );

            Assert.True(resolution.IsHandled);

            return resolution.Response;
        }
    }

    /// <summary>
    ///     Checks that a private built-in exemption can be answered without setting AD.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_APrivateNameOnTheDefaultList_IsServedWithoutAd()
    {
        Environment environment = new();

        DnsMessage response = await environment.AskAsync("www.corp.internal");

        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.Contains(response.Answers, record => record.Type == A);
        Assert.False(response.AuthenticData);
    }

    /// <summary>
    ///     Checks that a private name outside the configured exemptions fails public DNSSEC validation.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_APrivateNameOffTheList_IsServFail()
    {
        Environment environment = new();

        DnsMessage response = await environment.AskAsync("www.corp.lan");

        Assert.Equal(DnsResponseCodeEnum.ServerFailure, response.ResponseCode);
    }

    /// <summary>
    ///     Checks that adding an exemption at runtime allows the private answer without setting AD.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_AnEntryAddedToTheList_ServesTheNameWithoutAd()
    {
        Environment environment = new();
        Assert.Equal(
            DnsResponseCodeEnum.ServerFailure,
            (await environment.AskAsync("www.corp.lan")).ResponseCode
        );

        environment.SetInsecureDomains("corp.lan");

        DnsMessage response = await environment.AskAsync("www.corp.lan");
        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.False(response.AuthenticData);
    }

    /// <summary>
    ///     Checks that removing an exemption restores validation failure for the private name.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_AnEntryRemovedFromTheList_MakesTheNameBogusAgain()
    {
        Environment environment = new();
        Assert.Equal(
            DnsResponseCodeEnum.NoError,
            (await environment.AskAsync("www.corp.internal")).ResponseCode
        );

        environment.SetInsecureDomains("home.arpa");

        Assert.Equal(
            DnsResponseCodeEnum.ServerFailure,
            (await environment.AskAsync("www.corp.internal")).ResponseCode
        );
    }

    /// <summary>
    ///     Checks that normal public signatures still validate with private exemptions enabled.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_APublicSignedName_IsStillSecure()
    {
        Environment environment = new();

        DnsMessage response = await environment.AskAsync("www.example.com");

        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.True(response.AuthenticData);
    }

    /// <summary>
    ///     Checks that an unsigned version of the public answer still fails validation.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_AStrippedSignatureOnAPublicSignedName_IsStillServFail()
    {
        Environment environment = new();
        DnsMessage genuine = environment.Hierarchy.Respond(
            SignedHierarchy.ExampleAddress,
            DnsName.Parse("www.example.com"),
            A
        );
        genuine.Answers.RemoveAll(record => record.Type == DnsResourceRecordTypeEnum.RrSig);
        environment.Hierarchy.Client.AddResponse(
            SignedHierarchy.ExampleAddress,
            DnsName.Parse("www.example.com"),
            A,
            genuine
        );

        DnsMessage response = await environment.AskAsync("www.example.com");

        Assert.Equal(DnsResponseCodeEnum.ServerFailure, response.ResponseCode);
    }

    /// <summary>
    ///     Checks that a public alias is authenticated even when its target is exempt.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_ACnameFromAPublicNameIntoAListedDomain_IsStillValidated()
    {
        Environment environment = new();
        DnsMessage forged = environment.Hierarchy.Respond(
            SignedHierarchy.ExampleAddress,
            DnsName.Parse("www.example.com"),
            A
        );
        forged.Answers.Clear();
        forged.Answers.Add(
            new DnsResourceRecord(
                DnsName.Parse("www.example.com"),
                DnsResourceRecordTypeEnum.Cname,
                DnsClassEnum.Internet,
                300,
                DnsRecordDataCodecRegistry.Encode(
                    DnsResourceRecordTypeEnum.Cname,
                    new CnameRecordData(DnsName.Parse("www.corp.internal"))
                )
            )
        );
        environment.Hierarchy.Client.AddResponse(
            SignedHierarchy.ExampleAddress,
            DnsName.Parse("www.example.com"),
            A,
            forged
        );

        DnsMessage response = await environment.AskAsync("www.example.com");

        Assert.Equal(DnsResponseCodeEnum.ServerFailure, response.ResponseCode);
    }
}
