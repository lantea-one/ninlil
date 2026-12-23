using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Server.Core.AccessControl;
using Ninlil.Dns.Server.Core.ClientSubnet;
using Ninlil.Dns.Server.Core.Dns64;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Recursive.Validation;

// Define our namespace.
namespace Ninlil.Dns.Server.Recursive.Resolution;

/// <summary>
///     This class is the recursive step of query resolution, the last
///     <see cref="IDnsQueryResolver" /> <see cref="IDnsQueryDispatcher" /> tries, after the
///     authoritative and forwarding resolvers (see the dispatcher and
///     <c>DnsQueryProcessingPipeline</c> for the whole query path). It declines
///     (<see cref="DnsQueryResolution.NotHandled" />) unless recursion is allowed for the client,
///     the client set RD, and the question is class IN. Otherwise it resolves through
///     <see cref="IIterativeResolutionEngine" />, validates with <see cref="IDnssecValidator" />,
///     applies DNS64 when configured, and builds the response.
///     <para>
///         It is a singleton and reads <see cref="RecursiveServerOptions" /> through
///         <see cref="IOptionsMonitor{TOptions}" /> on every query, because
///         <see cref="IOptions{TOptions}" /> is computed once per process and would never see a
///         change written by <c>RecursiveSettingsController.Patch</c>.
///     </para>
/// </summary>
/// <param name="engine">The engine this resolver resolves through.</param>
/// <param name="validator">The DNSSEC validator this resolver checks answers with, when validation is on.</param>
/// <param name="options">The recursion and validation settings, read live (see the class summary).</param>
/// <param name="accessControlEngine">
///     The access-control engine, which can grant recursion to a client while
///     <see cref="RecursiveServerOptions.EnableRecursion" /> is off. <see langword="null" /> (the
///     default) grants nothing.
/// </param>
/// <param name="clientSubnetService">
///     The RFC 7871 EDNS Client Subnet service that builds the ECS option for the upstream
///     queries answering this client's question. <see langword="null" /> (the default) attaches
///     none, the same as <see cref="EdnsClientSubnetOptions.Enable" /> being off.
/// </param>
/// <param name="dns64Service">
///     The RFC 6147 DNS64 synthesis service. When it is enabled and an AAAA query comes back
///     <see cref="RecursiveResolutionStatusEnum.NoData" />, the resolver looks up A for the same
///     name and synthesizes AAAA records from it; no other query pays for the extra lookup. With
///     validation on, the A answer is validated first (RFC 6147 §5.5): a Bogus one is not used
///     (SERVFAIL as the RFC requires, or NODATA when the client set CD, which the RFC does not
///     cover), and a query with both DO and CD set is never
///     synthesized for, because that client wants the DNSSEC data and a synthesized answer has
///     none. <see langword="null" /> (the default) disables DNS64, the same as
///     <see cref="Dns64Options.Enable" /> being off.
/// </param>
/// <param name="localNetworkGuard">Answers local names before the resolver goes upstream.</param>
public class RecursiveQueryResolver(
    IIterativeResolutionEngine engine,
    IDnssecValidator validator,
    IOptionsMonitor<RecursiveServerOptions> options,
    IDnsAccessControlEngine accessControlEngine = null,
    EdnsClientSubnetService clientSubnetService = null,
    Dns64SynthesisService dns64Service = null,
    LocalNetworkGuard localNetworkGuard = null
) : IDnsQueryResolver
{
    /// <inheritdoc />
    public async ValueTask<DnsQueryResolution> TryResolveAsync(
        DnsQueryContext context,
        CancellationToken stoppingToken = default
    )
    {
        DnsMessage request = context.Request;

        // Read once per query, so a settings change applies to the next query (see the class
        // summary).
        RecursiveServerOptions currentOptions = options.CurrentValue;

        // An access-control rule granting RecursionAccess to the client's address allows
        // recursion for that client while EnableRecursion is off.
        bool recursionPermitted = await RecursionPermission.IsPermittedAsync(
            currentOptions,
            accessControlEngine,
            context.RemoteAddress,
            stoppingToken
        );

        if (!recursionPermitted || !request.RecursionDesired || request.Questions.Count == 0)
            return DnsQueryResolution.NotHandled;

        DnsQuestion question = request.Questions[0];

        if (question.Class != DnsClassEnum.Internet)
            return DnsQueryResolution.NotHandled;

        DnsQueryResolution local = await (
            localNetworkGuard ?? LocalNetworkGuard.Default
        ).TryResolveAsync(context, stoppingToken);
        if (local.IsHandled)
            return local;

        bool clientRequestedDnssec = request.Edns?.DnssecOk == true;

        // DNSSEC records are requested upstream whenever validation is on, whatever the client's
        // DO bit, because validation needs them; whether the client sees them is decided below.
        //
        // The ECS option is built once from the client's address and passed to every upstream
        // query for the client's question (including CNAME targets), but not to name server
        // address lookups, which are not the client's question.
        DnsEdnsOption clientSubnetOption = clientSubnetService?.BuildOutboundOption(
            context.RemoteAddress,
            request
        );

        FlightKey key = new(
            question,
            clientRequestedDnssec,
            request.CheckingDisabled,
            clientSubnetOption,
            currentOptions
        );
        Answer answer = await ResolveOnceAsync(key, stoppingToken);
        IterativeResolutionResult result = answer.Result;
        bool enforceBogus = answer.EnforceBogus;
        IReadOnlyList<DnsResourceRecord> synthesizedAaaa = answer.SynthesizedAaaa;
        bool didSynthesizeDns64Answer = synthesizedAaaa.Count > 0;
        bool filteredDns64Source = answer.FilteredDns64Source;
        bool answerFromCache = answer.FromCache;

        DnsMessage response = new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            RecursionDesired = request.RecursionDesired,
            RecursionAvailable = true,
            CheckingDisabled = request.CheckingDisabled,
            // Echoed back so the client can match this response to its query (as
            // AuthoritativeQueryResolver.CreateAnswerHeader does).
            Questions = [.. request.Questions],
            // RFC 6840 §5.8: AD is set only for a Secure answer to a client that set DO or AD,
            // so a client that never asked for DNSSEC never sees it. A synthesized DNS64 answer
            // is never marked authenticated, whatever the NoData answer's validation state: the
            // records were made here and signed by no one (see Dns64SynthesisService).
            AuthenticData = answer.Secure && (clientRequestedDnssec || request.AuthenticData),
            ResponseCode = enforceBogus
                ? DnsResponseCodeEnum.ServerFailure
                : result.Status switch
                {
                    RecursiveResolutionStatusEnum.Success => DnsResponseCodeEnum.NoError,
                    RecursiveResolutionStatusEnum.NxDomain => DnsResponseCodeEnum.NxDomain,
                    RecursiveResolutionStatusEnum.NoData => DnsResponseCodeEnum.NoError,
                    _ => DnsResponseCodeEnum.ServerFailure,
                },
        };

        if (request.Edns is not null)
            response.Edns = new DnsEdnsOptions(
                0,
                DnsQueryDispatcher.DefaultUdpPayloadSizeOctets,
                clientRequestedDnssec,
                []
            );

        if (!enforceBogus && result.Status == RecursiveResolutionStatusEnum.Success)
        {
            response.Answers.AddRange(result.Answer);

            if (clientRequestedDnssec)
            {
                // Each CNAME hop's RRSIGs, in chain order, then the final answer's, so a
                // validating client can check the whole chain itself. The NSEC and NSEC3
                // records that prove a wildcard expansion belong to the authority section
                // (RFC 4035 §3.1.3.3, RFC 5155 §7.2.6), with their RRSIGs.
                foreach (CnameChainHop hop in result.CnameChain)
                    AddPositiveDnssecRecords(response, hop.DnssecRecords);

                AddPositiveDnssecRecords(response, result.DnssecRecords);
            }
        }
        else if (didSynthesizeDns64Answer)
        {
            // A synthesized answer has no RRSIGs; nothing signed it.
            response.Answers.AddRange(synthesizedAaaa);
        }
        else if (
            !enforceBogus
            && result.Status
                is RecursiveResolutionStatusEnum.NxDomain
                    or RecursiveResolutionStatusEnum.NoData
            && result.Soa is not null
        )
        {
            response.AuthorityRecords.Add(result.Soa);

            if (clientRequestedDnssec)
                response.AuthorityRecords.AddRange(result.DnssecRecords);
        }

        if (answerFromCache)
            context.Outcome.SetSource(DnsAnswerSourceEnum.Cache);
        else
            context.Outcome.SetSource(DnsAnswerSourceEnum.Recursive, "recursive");

        return DnsQueryResolution.Handled(
            (localNetworkGuard ?? LocalNetworkGuard.Default).FilterUpstreamAnswer(
                context,
                response,
                filteredDns64Source
            )
        );
    }

    /// <summary>
    ///     The question compares names case-insensitively. The effective outbound subnet compares
    ///     by value. A settings reload starts a separate group even for the same question.
    /// </summary>
    private readonly record struct FlightKey(
        DnsQuestion Question,
        bool DnssecOk,
        bool CheckingDisabled,
        DnsEdnsOption ClientSubnet,
        RecursiveServerOptions Options
    );

    /// <summary>
    ///     Only the lookup, validation and synthesis are shared. Every client gets its own
    ///     message, question spelling, AD decision, policy checks and outcome.
    /// </summary>
    private sealed record Answer(
        IterativeResolutionResult Result,
        bool EnforceBogus,
        bool Secure,
        IReadOnlyList<DnsResourceRecord> SynthesizedAaaa,
        bool FilteredDns64Source,
        bool FromCache
    );

    private readonly ConcurrentDictionary<FlightKey, TaskCompletionSource<Answer>> _inFlight =
        new();

    /// <summary>Counts active lookup groups for the concurrency tests.</summary>
    internal int InFlightCount => _inFlight.Count;

    private async ValueTask<Answer> ResolveOnceAsync(FlightKey key, CancellationToken stoppingToken)
    {
        stoppingToken.ThrowIfCancellationRequested();
        TaskCompletionSource<Answer> candidate = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        TaskCompletionSource<Answer> flight = _inFlight.GetOrAdd(key, candidate);
        if (flight != candidate)
            return await flight.Task.WaitAsync(stoppingToken);

        Answer answer = null;
        try
        {
            Answer resolved = await ResolveAnswerAsync(key, stoppingToken);
            // A cancelled transport can report no response, allowing a stale result. Do not
            // publish that fallback on behalf of a leader whose request has ended.
            stoppingToken.ThrowIfCancellationRequested();
            answer = resolved;
            return answer;
        }
        finally
        {
            // The leader keeps its own exception or cancellation. Wake all remaining clients
            // with SERVFAIL on that path rather than sending a burst of replacement queries.
            _inFlight.TryRemove(
                new KeyValuePair<FlightKey, TaskCompletionSource<Answer>>(key, flight)
            );
            flight.SetResult(
                answer
                    ?? new Answer(
                        IterativeResolutionResult.ServFail(),
                        false,
                        false,
                        [],
                        false,
                        false
                    )
            );
        }
    }

    private async ValueTask<Answer> ResolveAnswerAsync(
        FlightKey key,
        CancellationToken stoppingToken
    )
    {
        DnsQuestion question = key.Question;
        RecursiveServerOptions currentOptions = key.Options;
        QueryBudget budget = new(currentOptions);
        IterativeResolutionResult result = await engine.ResolveAsync(
            question.Name,
            question.Type,
            question.Class,
            currentOptions.EnableDnssecValidation,
            budget,
            forceRootStart: false,
            key.ClientSubnet,
            stoppingToken
        );

        // RFC 4035 §3.2.2 lets a server skip validation when the client set CD (§4.6 covers the
        // CD and AD bits). This resolver validates either way, so CD only decides whether a
        // Bogus result becomes SERVFAIL or is returned to the client.
        DnssecValidationResult validation =
            currentOptions.EnableDnssecValidation
            && result.Status
                is RecursiveResolutionStatusEnum.Success
                    or RecursiveResolutionStatusEnum.NxDomain
                    or RecursiveResolutionStatusEnum.NoData
                ? await validator.ValidateAsync(
                    question.Name,
                    question.Type,
                    question.Class,
                    result,
                    budget,
                    stoppingToken
                )
                : DnssecValidationResult.Indeterminate("DNSSEC validation is disabled.");

        bool isBogus = validation.State == DnssecValidationStateEnum.Bogus;
        bool enforceBogus = isBogus && !key.CheckingDisabled;

        // RFC 6147 §5.5 item 3: a client that set DO and CD wants the DNSSEC data itself, so the
        // resolver does not synthesize and returns the data as a regular resolver would. The
        // §5.1.4 exclusion is skipped too, so the answer stays unedited.
        bool dns64Applies =
            !enforceBogus
            && dns64Service is { IsEnabled: true }
            && question.Type == DnsResourceRecordTypeEnum.Aaaa
            && !(key.DnssecOk && key.CheckingDisabled);

        // RFC 6147 §5.1.4: an AAAA record inside ::ffff:0:0/96 is not usable by an IPv6-only
        // client and counts as absent. An answer with only such records is treated as NoData
        // (MUST). An answer with other records too keeps only those (the default SHOULD) and
        // loses the RRSIGs over the AAAA RRset, which no longer match it. Either way the answer
        // was edited here, so it never carries AD.
        bool dns64FilteredAnswer = false;

        if (dns64Applies && result.Status == RecursiveResolutionStatusEnum.Success)
        {
            (IterativeResolutionResult filtered, bool changed) = ExcludeMappedAaaaRecords(result);

            if (changed)
            {
                result = filtered;
                dns64FilteredAnswer = true;
            }
        }

        // RFC 6147 §5.1.2: an AAAA lookup that ends in NXDOMAIN is returned as it is. Any other
        // RCODE is treated as RCODE 0 with an empty answer, and §5.1.3 treats a timeout as
        // SERVFAIL, so NoData (including an answer whose AAAA records were all excluded above)
        // and a failed lookup both lead to synthesis. A failed lookup here is
        // RecursiveResolutionStatusEnum.ServFail: every upstream or transport error, which the
        // engine does not tell apart by RCODE. A bogus result never reaches this branch as
        // ServFail: validation only runs on Success, NxDomain and NoData, and an enforced Bogus
        // result clears dns64Applies above (RFC 6147 §5.5).
        IReadOnlyList<DnsResourceRecord> synthesizedAaaa = [];
        bool dns64SourceBogus = false;
        bool filteredDns64Source = false;
        bool answerFromCache = result.AnswerFromCache;

        bool aaaaLookupFailed = result.Status == RecursiveResolutionStatusEnum.ServFail;

        if (
            dns64Applies
            && result.Status
                is RecursiveResolutionStatusEnum.NoData
                    or RecursiveResolutionStatusEnum.ServFail
        )
        {
            IterativeResolutionResult aResult = await engine.ResolveAsync(
                question.Name,
                DnsResourceRecordTypeEnum.A,
                question.Class,
                currentOptions.EnableDnssecValidation,
                budget,
                forceRootStart: false,
                key.ClientSubnet,
                stoppingToken
            );

            if (aResult.Status == RecursiveResolutionStatusEnum.Success)
            {
                // RFC 6147 §5.5: do not synthesize from an A answer that failed validation.
                // Secure, Insecure and Indeterminate answers are used.
                DnssecValidationResult aValidation = currentOptions.EnableDnssecValidation
                    ? await validator.ValidateAsync(
                        question.Name,
                        DnsResourceRecordTypeEnum.A,
                        question.Class,
                        aResult,
                        budget,
                        stoppingToken
                    )
                    : DnssecValidationResult.Indeterminate("DNSSEC validation is disabled.");
                dns64SourceBogus = aValidation.State == DnssecValidationStateEnum.Bogus;

                if (!dns64SourceBogus)
                {
                    IReadOnlyList<DnsResourceRecord> source = (
                        localNetworkGuard ?? LocalNetworkGuard.Default
                    ).FilterDns64Source(question.Name, aResult.Answer);
                    filteredDns64Source = source.Count != aResult.Answer.Count;
                    synthesizedAaaa = dns64Service.SynthesizeAaaaRecords(source, result.Soa);
                    if (synthesizedAaaa.Count > 0 || filteredDns64Source)
                        answerFromCache &= aResult.AnswerFromCache;
                }
            }
        }

        // A Bogus A answer is SERVFAIL for a client that did not set CD; a CD client gets the
        // plain NODATA of the AAAA lookup.
        bool dns64Servfail = dns64SourceBogus && !key.CheckingDisabled;
        enforceBogus |= dns64Servfail;

        bool didSynthesizeDns64Answer = synthesizedAaaa.Count > 0;

        // RFC 6147 §5.1.2: a synthesized answer after a failed AAAA lookup is a NOERROR answer.
        // If policy removes the source addresses, the result is NODATA. If the A lookup fails or
        // finds nothing, the client sees the AAAA error it would have seen without DNS64.
        if (aaaaLookupFailed && (didSynthesizeDns64Answer || filteredDns64Source))
            result = new IterativeResolutionResult(
                RecursiveResolutionStatusEnum.NoData,
                [],
                [],
                null,
                result.ZoneCutsTraversed
            );

        bool secure =
            !enforceBogus
            && !didSynthesizeDns64Answer
            && !filteredDns64Source
            && !dns64FilteredAnswer
            && validation.State == DnssecValidationStateEnum.Secure;
        return new Answer(
            result,
            enforceBogus,
            secure,
            synthesizedAaaa,
            filteredDns64Source,
            answerFromCache
        );
    }

    /// <summary>
    ///     This method removes the AAAA records inside <c>::ffff:0:0/96</c> from a successful AAAA
    ///     answer (RFC 6147 §5.1.4; see
    ///     <see cref="Dns64SynthesisService.IsExcludedAaaaAddress" />). When none is left it
    ///     returns a NoData result; otherwise it returns the answer without them and without the
    ///     RRSIGs that cover the AAAA RRset.
    /// </summary>
    /// <returns>
    ///     The result to use and whether it differs from <paramref name="result" />; an answer
    ///     with no excluded record comes back unchanged.
    /// </returns>
    private static (IterativeResolutionResult Result, bool Changed) ExcludeMappedAaaaRecords(
        IterativeResolutionResult result
    )
    {
        List<DnsResourceRecord> kept = [];
        int excluded = 0;
        int keptAaaa = 0;

        foreach (DnsResourceRecord record in result.Answer)
        {
            if (record.Type != DnsResourceRecordTypeEnum.Aaaa)
            {
                kept.Add(record);
                continue;
            }

            if (
                DnsRecordDataCodecRegistry.Decode(record.Type, record.Data) is AaaaRecordData aaaa
                && Dns64SynthesisService.IsExcludedAaaaAddress(aaaa.Address)
            )
            {
                excluded++;
                continue;
            }

            keptAaaa++;
            kept.Add(record);
        }

        if (excluded == 0)
            return (result, false);

        if (keptAaaa == 0)
            return (
                new IterativeResolutionResult(
                    RecursiveResolutionStatusEnum.NoData,
                    [],
                    [],
                    null,
                    result.ZoneCutsTraversed
                ),
                true
            );

        List<DnsResourceRecord> dnssecRecords =
        [
            .. result.DnssecRecords.Where(record =>
                !(
                    record.Type == DnsResourceRecordTypeEnum.RrSig
                    && DnsRecordDataCodecRegistry.Decode(record.Type, record.Data)
                        is RrSigRecordData { TypeCovered: DnsResourceRecordTypeEnum.Aaaa }
                )
            ),
        ];

        return (result with { Answer = kept, DnssecRecords = dnssecRecords }, true);
    }

    /// <summary>
    ///     This method adds the DNSSEC records of a positive answer for a DO client: RRSIGs over
    ///     the answer go to the answer section; NSEC and NSEC3 records and the RRSIGs over them go
    ///     to the authority section.
    /// </summary>
    private static void AddPositiveDnssecRecords(
        DnsMessage response,
        IReadOnlyList<DnsResourceRecord> dnssecRecords
    )
    {
        foreach (DnsResourceRecord record in dnssecRecords)
            (IsDenialProof(record) ? response.AuthorityRecords : response.Answers).Add(record);
    }

    /// <summary>
    ///     This method tells whether a record is an NSEC or NSEC3 record, or an RRSIG covering
    ///     one.
    /// </summary>
    private static bool IsDenialProof(DnsResourceRecord record) =>
        record.Type is DnsResourceRecordTypeEnum.Nsec or DnsResourceRecordTypeEnum.Nsec3
        || (
            record.Type == DnsResourceRecordTypeEnum.RrSig
            && DnsRecordDataCodecRegistry.Decode(record.Type, record.Data)
                is RrSigRecordData
                {
                    TypeCovered: DnsResourceRecordTypeEnum.Nsec or DnsResourceRecordTypeEnum.Nsec3
                }
        );
}
