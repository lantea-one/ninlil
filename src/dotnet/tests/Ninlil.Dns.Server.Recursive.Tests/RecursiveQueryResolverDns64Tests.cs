using System.Net;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.Dns64;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Recursive.Resolution;
using Ninlil.Dns.Server.Recursive.Tests.Fakes;
using Ninlil.Dns.Server.Recursive.Validation;

// Define our namespace.
namespace Ninlil.Dns.Server.Recursive.Tests;

/// <summary>
///     This class tests how <see cref="RecursiveQueryResolver" /> validates the A answer behind a
///     DNS64 synthesis (RFC 6147 §5.5). It uses a fake engine with canned AAAA (NODATA) and A
///     results and a validator whose outcome depends on the queried type, so the AAAA lookup and
///     the A lookup can validate differently. It also covers the exclusion of IPv4-mapped AAAA
///     records (RFC 6147 §5.1.4) with canned AAAA answers, and the AAAA error rules of
///     RFC 6147 §5.1.2 (NXDOMAIN is returned, any other failure synthesizes, bogus never does).
/// </summary>
public sealed class RecursiveQueryResolverDns64Tests
{
    private static readonly DnsName QueriedName = DnsName.Parse("example.com");

    /// <summary>
    ///     This class is a validator that returns one result for A queries and another for the
    ///     rest.
    /// </summary>
    private sealed class PerTypeValidator(
        DnssecValidationResult aResult,
        DnssecValidationResult otherResult
    ) : IDnssecValidator
    {
        /// <summary>
        ///     Supplies the selected DNSSEC verdict so the fixture can isolate synthesis policy.
        /// </summary>
        public Task<DnssecValidationResult> ValidateAsync(
            DnsName queriedName,
            DnsResourceRecordTypeEnum queriedType,
            DnsClassEnum recordClass,
            IterativeResolutionResult iterativeResult,
            QueryBudget budget,
            CancellationToken stoppingToken = default,
            IDnssecRecordFetcher fetcher = null
        ) => Task.FromResult(queriedType == DnsResourceRecordTypeEnum.A ? aResult : otherResult);
    }

    /// <summary>A network-specific DNS64 prefix must not hide a private address from rebind policy.</summary>
    [Theory]
    [InlineData("192.168.1.10", false, true)]
    [InlineData("192.168.1.10", true, false)]
    [InlineData("93.184.215.14", false, false)]
    public async Task TryResolveAsync_Dns64WithRebindProtection_ChecksSourceBeforeSynthesis(
        string address,
        bool exempt,
        bool blocked
    )
    {
        FakeIterativeResolutionEngine engine = new();
        engine.AddResult(
            QueriedName,
            DnsResourceRecordTypeEnum.Aaaa,
            new IterativeResolutionResult(RecursiveResolutionStatusEnum.NoData, [], [], null, [])
        );
        engine.AddResult(
            QueriedName,
            DnsResourceRecordTypeEnum.A,
            new IterativeResolutionResult(
                RecursiveResolutionStatusEnum.Success,
                [
                    new DnsResourceRecord(
                        QueriedName,
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet,
                        300,
                        IPAddress.Parse(address).GetAddressBytes()
                    ),
                ],
                [],
                null,
                []
            )
        );
        DnsHygieneOptions options = new()
        {
            RebindProtection = true,
            RebindProtectionExemptDomains = exempt ? ["EXAMPLE.com."] : [],
        };
        RecursiveQueryResolver resolver = new(
            engine,
            new PerTypeValidator(DnssecValidationResult.Secure(), DnssecValidationResult.Secure()),
            new StaticOptionsMonitor<RecursiveServerOptions>(new() { EnableRecursion = true }),
            dns64Service: new Dns64SynthesisService(
                new StaticOptionsMonitor<Dns64Options>(
                    new() { Enable = true, SynthesisPrefix = "2001:db8:64::/96" }
                )
            ),
            localNetworkGuard: new LocalNetworkGuard(
                new StaticOptionsMonitor<DnsHygieneOptions>(options),
                []
            )
        );
        DnsQueryContext context = new(
            new DnsMessage
            {
                RecursionDesired = true,
                AuthenticData = true,
                Questions =
                [
                    new DnsQuestion(
                        QueriedName,
                        DnsResourceRecordTypeEnum.Aaaa,
                        DnsClassEnum.Internet
                    ),
                ],
            },
            DnsTransportProtocolEnum.Udp,
            IPAddress.Loopback,
            DateTimeOffset.UtcNow
        );
        DnsMessage response = (await resolver.TryResolveAsync(context)).Response;
        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.Equal(blocked ? 0 : 1, response.Answers.Count);
        Assert.False(response.AuthenticData);
        Assert.Equal(
            blocked ? DnsBlockKindEnum.Rebind : (DnsBlockKindEnum?)null,
            context.Outcome.BlockKind
        );
    }

    private static async Task<DnsMessage> AskAsync(
        DnssecValidationResult aValidation,
        bool checkingDisabled = false,
        bool dnssecOk = false,
        uint aTimeToLive = 300,
        uint? negativeSoaTimeToLive = null
    )
    {
        FakeIterativeResolutionEngine engine = new();
        engine.AddResult(
            QueriedName,
            DnsResourceRecordTypeEnum.Aaaa,
            new IterativeResolutionResult(
                RecursiveResolutionStatusEnum.NoData,
                [],
                [],
                negativeSoaTimeToLive is { } soaTtl
                    ? new DnsResourceRecord(
                        QueriedName,
                        DnsResourceRecordTypeEnum.Soa,
                        DnsClassEnum.Internet,
                        soaTtl,
                        DnsRecordDataCodecRegistry.Encode(
                            DnsResourceRecordTypeEnum.Soa,
                            new SoaRecordData(
                                DnsName.Parse("ns.example.com"),
                                DnsName.Parse("hostmaster.example.com"),
                                1,
                                3600,
                                600,
                                86400,
                                300
                            )
                        )
                    )
                    : null,
                []
            )
        );
        engine.AddResult(
            QueriedName,
            DnsResourceRecordTypeEnum.A,
            new IterativeResolutionResult(
                RecursiveResolutionStatusEnum.Success,
                [
                    new DnsResourceRecord(
                        QueriedName,
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet,
                        aTimeToLive,
                        DnsRecordDataCodecRegistry.Encode(
                            DnsResourceRecordTypeEnum.A,
                            new ARecordData(IPAddress.Parse("198.41.0.4"))
                        )
                    ),
                ],
                [],
                null,
                []
            )
        );

        RecursiveQueryResolver resolver = new(
            engine,
            new PerTypeValidator(aValidation, DnssecValidationResult.Secure()),
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new RecursiveServerOptions { EnableRecursion = true }
            ),
            dns64Service: new Dns64SynthesisService(
                new StaticOptionsMonitor<Dns64Options>(new Dns64Options { Enable = true })
            )
        );
        DnsMessage request = new()
        {
            RecursionDesired = true,
            CheckingDisabled = checkingDisabled,
            Questions =
            [
                new DnsQuestion(QueriedName, DnsResourceRecordTypeEnum.Aaaa, DnsClassEnum.Internet),
            ],
        };

        if (dnssecOk)
            request.Edns = new DnsEdnsOptions(0, 1232, true, []);

        DnsQueryResolution resolution = await resolver.TryResolveAsync(
            new DnsQueryContext(
                request,
                DnsTransportProtocolEnum.Udp,
                IPAddress.Parse("203.0.113.5"),
                DateTimeOffset.UtcNow
            )
        );

        Assert.True(resolution.IsHandled);

        return resolution.Response;
    }

    /// <summary>Returns SERVFAIL for a bogus A result when the client requests checking.</summary>
    [Fact]
    public async Task TryResolveAsync_ABogusAAnswerWithCdClear_IsServFail()
    {
        DnsMessage response = await AskAsync(DnssecValidationResult.Bogus("test"));

        Assert.Equal(DnsResponseCodeEnum.ServerFailure, response.ResponseCode);
        Assert.Empty(response.Answers);
    }

    /// <summary>
    ///     Returns NODATA without synthesis for a bogus A result when CD is set and DO is clear.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_ABogusAAnswerWithCdSetAndDoClear_IsNoDataWithoutSynthesis()
    {
        DnsMessage response = await AskAsync(
            DnssecValidationResult.Bogus("test"),
            checkingDisabled: true
        );

        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.Empty(response.Answers);
    }

    /// <summary>
    ///     Leaves synthesis to a client requesting both DO and CD even if the A result is secure.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_ADoAndCdClient_GetsNoSynthesisEvenWhenTheAAnswerIsSecure()
    {
        DnsMessage response = await AskAsync(
            DnssecValidationResult.Secure(),
            checkingDisabled: true,
            dnssecOk: true
        );

        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        Assert.Empty(response.Answers);
    }

    /// <summary>Synthesizes an AAAA answer from secure A data with AD clear.</summary>
    [Fact]
    public async Task TryResolveAsync_ASecureAAnswer_IsSynthesizedWithoutAd()
    {
        DnsMessage response = await AskAsync(DnssecValidationResult.Secure(), dnssecOk: true);

        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        DnsResourceRecord answer = Assert.Single(response.Answers);
        Assert.Equal(DnsResourceRecordTypeEnum.Aaaa, answer.Type);
        Assert.False(response.AuthenticData);
    }

    /// <summary>Applies the synthetic answer TTL rule in RFC 6147 §5.1.7.</summary>
    [Theory]
    // RFC 6147 §5.1.7: the smaller of the A record's TTL and the SOA TTL of the negative answer.
    [InlineData(300u, 60u, 60u)]
    [InlineData(300u, 900u, 300u)]
    // Without a SOA: the smaller of the A record's TTL and 600 seconds.
    [InlineData(3600u, null, 600u)]
    [InlineData(120u, null, 120u)]
    public async Task TryResolveAsync_ASynthesizedAnswer_HasTheRfc6147Section5_1_7Ttl(
        uint aTimeToLive,
        uint? soaTimeToLive,
        uint expected
    )
    {
        DnsMessage response = await AskAsync(
            DnssecValidationResult.Insecure(),
            aTimeToLive: aTimeToLive,
            negativeSoaTimeToLive: soaTimeToLive
        );

        Assert.Equal(expected, Assert.Single(response.Answers).TimeToLive);
    }

    /// <summary>Synthesizes an AAAA reply from an insecure A answer.</summary>
    [Fact]
    public async Task TryResolveAsync_AnInsecureAAnswer_IsSynthesized()
    {
        DnsMessage response = await AskAsync(DnssecValidationResult.Insecure());

        Assert.Single(response.Answers);
    }

    private static DnsResourceRecord AaaaRecord(string address) =>
        new(
            QueriedName,
            DnsResourceRecordTypeEnum.Aaaa,
            DnsClassEnum.Internet,
            300,
            DnsRecordDataCodecRegistry.Encode(
                DnsResourceRecordTypeEnum.Aaaa,
                new AaaaRecordData(IPAddress.Parse(address))
            )
        );

    /// <summary>
    ///     This method builds an RRSIG over the AAAA RRset; the signature bytes are never checked
    ///     because the fake validator decides the outcome.
    /// </summary>
    private static DnsResourceRecord AaaaSignature() =>
        new(
            QueriedName,
            DnsResourceRecordTypeEnum.RrSig,
            DnsClassEnum.Internet,
            300,
            DnsRecordDataCodecRegistry.Encode(
                DnsResourceRecordTypeEnum.RrSig,
                new RrSigRecordData(
                    DnsResourceRecordTypeEnum.Aaaa,
                    DnssecAlgorithmEnum.EcdsaP256Sha256,
                    2,
                    300,
                    2_000_000_000,
                    1_000_000_000,
                    1,
                    DnsName.Parse("example.com"),
                    [1, 2, 3]
                )
            )
        );

    /// <summary>
    ///     This method asks the AAAA question when the engine answers it with
    ///     <paramref name="aaaaAddresses" /> (and its RRSIG) and answers the A question with
    ///     198.41.0.4. The AAAA validation is Secure, so a surviving AD bit would show.
    /// </summary>
    private static async Task<DnsMessage> AskWithAaaaAnswerAsync(
        string[] aaaaAddresses,
        bool checkingDisabled = false
    )
    {
        FakeIterativeResolutionEngine engine = new();
        engine.AddResult(
            QueriedName,
            DnsResourceRecordTypeEnum.Aaaa,
            new IterativeResolutionResult(
                RecursiveResolutionStatusEnum.Success,
                [.. aaaaAddresses.Select(AaaaRecord)],
                [AaaaSignature()],
                null,
                []
            )
        );
        engine.AddResult(
            QueriedName,
            DnsResourceRecordTypeEnum.A,
            new IterativeResolutionResult(
                RecursiveResolutionStatusEnum.Success,
                [
                    new DnsResourceRecord(
                        QueriedName,
                        DnsResourceRecordTypeEnum.A,
                        DnsClassEnum.Internet,
                        300,
                        DnsRecordDataCodecRegistry.Encode(
                            DnsResourceRecordTypeEnum.A,
                            new ARecordData(IPAddress.Parse("198.41.0.4"))
                        )
                    ),
                ],
                [],
                null,
                []
            )
        );

        RecursiveQueryResolver resolver = new(
            engine,
            new PerTypeValidator(DnssecValidationResult.Secure(), DnssecValidationResult.Secure()),
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new RecursiveServerOptions { EnableRecursion = true }
            ),
            dns64Service: new Dns64SynthesisService(
                new StaticOptionsMonitor<Dns64Options>(new Dns64Options { Enable = true })
            )
        );
        DnsMessage request = new()
        {
            RecursionDesired = true,
            CheckingDisabled = checkingDisabled,
            Questions =
            [
                new DnsQuestion(QueriedName, DnsResourceRecordTypeEnum.Aaaa, DnsClassEnum.Internet),
            ],
            Edns = new DnsEdnsOptions(0, 1232, true, []),
        };

        DnsQueryResolution resolution = await resolver.TryResolveAsync(
            new DnsQueryContext(
                request,
                DnsTransportProtocolEnum.Udp,
                IPAddress.Parse("203.0.113.5"),
                DateTimeOffset.UtcNow
            )
        );

        Assert.True(resolution.IsHandled);

        return resolution.Response;
    }

    private static IPAddress AddressOf(DnsResourceRecord record) =>
        ((AaaaRecordData)DnsRecordDataCodecRegistry.Decode(record.Type, record.Data)).Address;

    /// <summary>
    ///     Synthesizes from A when the upstream AAAA answer contains only mapped addresses and clears
    ///     AD.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_AnAaaaAnswerOfOnlyMappedAddresses_IsSynthesizedFromTheAAnswerWithoutAd()
    {
        DnsMessage response = await AskWithAaaaAnswerAsync(["::ffff:192.0.2.1"]);

        DnsResourceRecord answer = Assert.Single(response.Answers);
        Assert.Equal(IPAddress.Parse("64:ff9b::c629:4"), AddressOf(answer));
        Assert.False(response.AuthenticData);
    }

    /// <summary>
    ///     Filters mapped addresses from a mixed AAAA answer and omits its signature and AD.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_AnAaaaAnswerWithMappedAndRealAddresses_KeepsOnlyTheRealOnesAndDropsTheSignatureAndAd()
    {
        // RFC 6147 §5.1.4: the default is to build the answer from the AAAA records outside the
        // excluded range; the RRSIG over the original RRset no longer matches and goes too.
        DnsMessage response = await AskWithAaaaAnswerAsync(["::ffff:192.0.2.1", "2001:db8::1"]);

        DnsResourceRecord answer = Assert.Single(response.Answers);
        Assert.Equal(DnsResourceRecordTypeEnum.Aaaa, answer.Type);
        Assert.Equal(IPAddress.Parse("2001:db8::1"), AddressOf(answer));
        Assert.False(response.AuthenticData);
    }

    /// <summary>
    ///     Preserves the existing AAAA answer, its signature and AD when no mapped addresses are
    ///     present.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_AnAaaaAnswerWithoutMappedAddresses_KeepsSignatureAndAd()
    {
        DnsMessage response = await AskWithAaaaAnswerAsync(["2001:db8::1"]);

        Assert.Equal(2, response.Answers.Count);
        Assert.Contains(response.Answers, record => record.Type == DnsResourceRecordTypeEnum.RrSig);
        Assert.True(response.AuthenticData);
    }

    /// <summary>Preserves the upstream mapped AAAA answer if the client sets DO and CD.</summary>
    [Fact]
    public async Task TryResolveAsync_ADoAndCdClient_GetsTheMappedAaaaAnswerUnchanged()
    {
        // RFC 6147 §5.5: DO and CD together mean the client wants the data as it came.
        DnsMessage response = await AskWithAaaaAnswerAsync(
            ["::ffff:192.0.2.1"],
            checkingDisabled: true
        );

        Assert.Equal(2, response.Answers.Count);
        Assert.Equal(IPAddress.Parse("::ffff:192.0.2.1"), AddressOf(response.Answers[0]));
    }

    /// <summary>
    ///     This method asks the AAAA question when the engine answers it with
    ///     <paramref name="aaaaResult" /> and the A question with <paramref name="aResult" />
    ///     (an A record, 198.41.0.4, when <see langword="null" />). The validator returns
    ///     <paramref name="aaaaValidation" /> for the AAAA lookup.
    /// </summary>
    private static async Task<DnsMessage> AskWithAaaaResultAsync(
        IterativeResolutionResult aaaaResult,
        DnssecValidationResult aaaaValidation,
        IterativeResolutionResult aResult = null
    )
    {
        FakeIterativeResolutionEngine engine = new();
        engine.AddResult(QueriedName, DnsResourceRecordTypeEnum.Aaaa, aaaaResult);
        engine.AddResult(
            QueriedName,
            DnsResourceRecordTypeEnum.A,
            aResult
                ?? new IterativeResolutionResult(
                    RecursiveResolutionStatusEnum.Success,
                    [
                        new DnsResourceRecord(
                            QueriedName,
                            DnsResourceRecordTypeEnum.A,
                            DnsClassEnum.Internet,
                            300,
                            DnsRecordDataCodecRegistry.Encode(
                                DnsResourceRecordTypeEnum.A,
                                new ARecordData(IPAddress.Parse("198.41.0.4"))
                            )
                        ),
                    ],
                    [],
                    null,
                    []
                )
        );

        RecursiveQueryResolver resolver = new(
            engine,
            new PerTypeValidator(DnssecValidationResult.Secure(), aaaaValidation),
            new StaticOptionsMonitor<RecursiveServerOptions>(
                new RecursiveServerOptions { EnableRecursion = true }
            ),
            dns64Service: new Dns64SynthesisService(
                new StaticOptionsMonitor<Dns64Options>(new Dns64Options { Enable = true })
            )
        );
        DnsMessage request = new()
        {
            RecursionDesired = true,
            Questions =
            [
                new DnsQuestion(QueriedName, DnsResourceRecordTypeEnum.Aaaa, DnsClassEnum.Internet),
            ],
        };

        DnsQueryResolution resolution = await resolver.TryResolveAsync(
            new DnsQueryContext(
                request,
                DnsTransportProtocolEnum.Udp,
                IPAddress.Parse("203.0.113.5"),
                DateTimeOffset.UtcNow
            )
        );

        Assert.True(resolution.IsHandled);

        return resolution.Response;
    }

    /// <summary>
    ///     Uses a successful A lookup to synthesize a reply when the AAAA lookup fails.
    /// </summary>
    [Fact]
    public async Task TryResolveAsync_AnAaaaLookupThatFails_IsSynthesizedFromTheAAnswer()
    {
        // RFC 6147 §5.1.2: any RCODE other than NXDOMAIN counts as NOERROR with an empty answer
        // (§5.1.3: a timeout is SERVFAIL). The engine reports every upstream error, REFUSED
        // included, as ServFail.
        DnsMessage response = await AskWithAaaaResultAsync(
            IterativeResolutionResult.ServFail(),
            DnssecValidationResult.Indeterminate("not validated")
        );

        Assert.Equal(DnsResponseCodeEnum.NoError, response.ResponseCode);
        DnsResourceRecord answer = Assert.Single(response.Answers);
        Assert.Equal(IPAddress.Parse("64:ff9b::c629:4"), AddressOf(answer));
        Assert.False(response.AuthenticData);
    }

    /// <summary>Preserves the AAAA error when neither address family can be resolved.</summary>
    [Fact]
    public async Task TryResolveAsync_AnAaaaLookupThatFailsAndAFailsToo_KeepsTheAaaaError()
    {
        DnsMessage response = await AskWithAaaaResultAsync(
            IterativeResolutionResult.ServFail(),
            DnssecValidationResult.Indeterminate("not validated"),
            IterativeResolutionResult.ServFail()
        );

        Assert.Equal(DnsResponseCodeEnum.ServerFailure, response.ResponseCode);
        Assert.Empty(response.Answers);
    }

    /// <summary>Preserves an AAAA NXDOMAIN response without synthesizing.</summary>
    [Fact]
    public async Task TryResolveAsync_AnAaaaNxDomain_IsReturnedWithoutSynthesis()
    {
        // RFC 6147 §5.1.2: RCODE 3 is handled as in normal DNS operation.
        DnsMessage response = await AskWithAaaaResultAsync(
            new IterativeResolutionResult(RecursiveResolutionStatusEnum.NxDomain, [], [], null, []),
            DnssecValidationResult.Insecure()
        );

        Assert.Equal(DnsResponseCodeEnum.NxDomain, response.ResponseCode);
        Assert.Empty(response.Answers);
    }

    /// <summary>Returns SERVFAIL for a bogus AAAA answer without using an A fallback.</summary>
    [Fact]
    public async Task TryResolveAsync_ABogusAaaaAnswer_IsServFailWithoutSynthesis()
    {
        // RFC 6147 §5.5: a bogus AAAA answer is never replaced by a synthesized one.
        DnsMessage response = await AskWithAaaaResultAsync(
            new IterativeResolutionResult(RecursiveResolutionStatusEnum.NoData, [], [], null, []),
            DnssecValidationResult.Bogus("test")
        );

        Assert.Equal(DnsResponseCodeEnum.ServerFailure, response.ResponseCode);
        Assert.Empty(response.Answers);
    }
}
