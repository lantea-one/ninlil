using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.AccessControl;
using Ninlil.Dns.Server.Core.ClientSubnet;
using Ninlil.Dns.Server.Core.Forwarding;
using Ninlil.Dns.Server.Core.Hygiene;
using Ninlil.Dns.Server.Core.Resolution;
using Ninlil.Dns.Server.Forwarding.Caching;
using Ninlil.Dns.Server.Forwarding.Validation;
using Ninlil.Dns.Server.Recursive;
using Ninlil.Dns.Server.Recursive.Resolution;
using Ninlil.Dns.Server.Recursive.Validation;

// Define our namespace.
namespace Ninlil.Dns.Server.Forwarding;

/// <summary>
///     This class is the forwarding step of query resolution. It is an
///     <see cref="IDnsQueryResolver" /> registered between the authoritative and recursive
///     resolvers (see
///     <see cref="Extension.ServiceCollectionForwardingExtension.AddNinlilDnsServerForwarding" />),
///     so <see cref="DnsQueryDispatcher" /> offers it every name this server does not host (see
///     the dispatcher and <c>DnsQueryProcessingPipeline</c> for the whole query path). The
///     forwarder set is the closest enabled forwarder zone's addresses, then the matching client or
///     group set, then the global forwarders. Each forwarder has its own
///     <see cref="ForwardingOptions.PerForwarderTimeout" />.
///     <para>
///         <b>Who is forwarded for.</b> Forwarding is recursive service, so it needs a QUERY with
///         RD set (RFC 1034 §4.3.1: without RD the server answers from local data only) from a
///         client allowed recursion by <see cref="RecursionPermission" />, the rule
///         <see cref="RecursiveQueryResolver" /> uses: <see cref="RecursiveServerOptions.EnableRecursion" />
///         on, or an access rule granting the client recursion access. Any other query is
///         <see cref="DnsQueryResolution.NotHandled" />.
///     </para>
///     <para>
///         <b>Host names.</b> Without a proxy, the host name of a forwarder is resolved by
///         <see cref="ForwarderEndpointCache" />. While its address is unknown (the first lookup
///         has not finished, or never succeeded) the forwarder is skipped for the query and the
///         next one is tried; the query never waits for DNS.
///     </para>
///     <para>
///         <b>Upstream failures.</b> An upstream that does not answer, or answers SERVFAIL,
///         REFUSED, NOTIMP, FORMERR or any other code except NOERROR and NXDOMAIN, has failed: it
///         counts against its health and the next forwarder is tried. NXDOMAIN and NOERROR are
///         answers and end the search. When every forwarder has failed, a stale cached answer is
///         served if the RFC 8767 setting allows it. Otherwise a proxied set returns SERVFAIL
///         to keep the question off direct connections. Without a proxy the dispatcher can try
///         <see cref="RecursiveQueryResolver" />.
///     </para>
///     <para>
///         <b>The outbound query.</b> Every hop gets a query built for it (see
///         <see cref="BuildOutboundRequest" />), never the client's message. The client's EDNS
///         options (cookie, padding, NSID and so on) and its TSIG are never relayed. The upstream
///         gets an OPT record only when the client sent EDNS, validation is on or an ECS option
///         was built; it keeps the client's payload size and DO bit, carries the built ECS option
///         as its only option and passes the client's CD bit through.
///     </para>
///     <para>
///         <b>DNSSEC.</b> When <see cref="RecursiveServerOptions.EnableDnssecValidation" /> is
///         on and the forwarder set allows it, the query sent upstream has EDNS with DO and CD set, whatever the client sent
///         (RFC 6840 §5.9: a validating resolver sets CD upstream, so the upstream returns the
///         data and its signatures even when its own validation fails).
///         Each answer is then checked locally with the same <see cref="IDnssecValidator" /> as
///         an iterative answer: the CNAME chain is rebuilt from the answer section, a negative
///         answer or a wildcard expansion carries the NSEC or NSEC3 proof the validator needs,
///         and the DS and DNSKEY records of the chain of trust are asked of the same
///         forwarders (see <see cref="ForwarderDnssecRecordFetcher" />), so the iterative engine
///         is not needed and a network that only reaches its forwarders still validates. A
///         <see cref="DnssecValidationStateEnum.Bogus" /> answer counts as a failed forwarder, so
///         the next one is tried, unless the client set CD (RFC 4035 §3.2.2): it then gets the
///         data without AD, and the answer is not cached. Every other result is accepted.
///         A conditional-forwarder zone validates only when its
///         <see cref="ZoneEntity.ValidateDnssec" /> switch is on (it is off by default, because a
///         private zone has no chain of trust from the public root); global and scoped forwarders follow
///         the global setting. A query for a name on the Insecure domain list
///         (<see cref="InsecureDomainPolicy" />) is accepted as Insecure whatever the switch says.
///     </para>
///     <para>
///         <b>The reply.</b> The reply is built per client with
///         <see cref="ForwardedResponseShaper" />, never passed through. AD is set only for
///         an answer this server validated as Secure, to a client that set DO or AD; the
///         upstream's AD bit is ignored, also when validation is off. A client without DO gets
///         no RRSIG, NSEC or NSEC3 records, a client without EDNS gets no OPT record, and no
///         upstream EDNS option reaches any client.
///     </para>
///     <para>
///         <b>Caching.</b> Answers are cached inside this resolver rather than around the
///         dispatcher, because only this resolver knows which forwarder set and ECS subnet a query
///         uses, and both are part of the cache key (see <see cref="ForwardedResponseCacheKey" />).
///         The lookup happens after the forwarder set is chosen and before anything is sent; an
///         accepted, cacheable answer is stored (as received, with whether it was Secure)
///         before the reply is shaped. The cache is flushed when the Insecure domain list changes,
///         because it remembers whether an answer was Secure. The pipeline filters
///         whatever the dispatcher returns, so a cache hit is filtered per client like a fresh
///         answer. When every forwarder fails, an expired answer is served stale if the
///         server-wide RFC 8767 serve-stale setting allows it.
///     </para>
///     <para>
///         <b>Identical queries in flight.</b> While the response cache is on, the first query
///         that misses the cache for a key sends the upstream query and registers itself; an
///         identical query that arrives meanwhile waits for it instead of sending its own copy.
///         A waiting query is only ever answered from the cache, so it gets the answer a query
///         of its own would have got. When the cache has nothing afterwards (every forwarder
///         failed, the answer was not cacheable, it was Bogus for a client that set CD, or the
///         first query was cancelled), the waiting query runs its own attempt and does not
///         adopt the first query's outcome. Cancelling a waiting query stops only its wait.
///     </para>
/// </summary>
/// <param name="forwarderSets">
///     The in-memory copy of the zones and configured forwarders that the forwarder set of
///     each query is chosen from.
/// </param>
/// <param name="clients">Every registered forwarder client, one per protocol.</param>
/// <param name="endpoints">
///     Parses each definition string once and holds the resolved address of a host-name
///     forwarder; a forwarder whose address is not known yet is skipped for the query.
/// </param>
/// <param name="healthTracker">Tracks per-forwarder health for the round-robin strategy.</param>
/// <param name="dnssecValidator">Validates a forwarded answer's DNSSEC status locally.</param>
/// <param name="forwardingOptions">
///     The <see cref="ForwardingOptions.Enable" /> switch, failover strategy and timeout, read
///     live through <see cref="IOptionsMonitor{TOptions}" /> rather than
///     <see cref="IOptions{TOptions}" />, so a <c>ForwardingSettingsController.Patch</c> applies
///     to the next query without a restart.
/// </param>
/// <param name="recursiveOptions">
///     Read live for <see cref="RecursiveServerOptions.EnableDnssecValidation" /> and to build
///     the <see cref="QueryBudget" /> that bounds a validation's DS and DNSKEY lookups, so a
///     <c>RecursiveSettingsController.Patch</c> applies without a restart.
/// </param>
/// <param name="logger">The logger this resolver records a forwarder failure or Bogus result to.</param>
/// <param name="clientSubnetService">
///     The RFC 7871 EDNS Client Subnet service that builds the ECS option attached to each
///     forwarded query. <see langword="null" /> (the default) attaches none, the same as
///     <see cref="EdnsClientSubnetOptions.Enable" /> being off.
/// </param>
/// <param name="responseCache">
///     The forwarded-response cache. <see langword="null" /> (the default) sends every query
///     upstream.
/// </param>
/// <param name="insecureDomains">
///     The Insecure domain list whose changes flush <paramref name="responseCache" />.
///     <see langword="null" /> (the default) never flushes.
/// </param>
/// <param name="accessControlEngine">
///     The access-control engine that can grant recursion access to a client while
///     <see cref="RecursiveServerOptions.EnableRecursion" /> is off (see
///     <see cref="RecursionPermission" />). <see langword="null" /> (the default) grants nothing.
/// </param>
/// <param name="trustAnchors">Current root trust anchors used to separate shared validated answers.</param>
/// <param name="localNetworkGuard">Answers local names before the resolver goes upstream.</param>
public sealed class ForwarderQueryResolver(
    ForwarderSetCache forwarderSets,
    IEnumerable<IUpstreamForwarderClient> clients,
    ForwarderEndpointCache endpoints,
    ForwarderHealthTracker healthTracker,
    IDnssecValidator dnssecValidator,
    IOptionsMonitor<ForwardingOptions> forwardingOptions,
    IOptionsMonitor<RecursiveServerOptions> recursiveOptions,
    ILogger<ForwarderQueryResolver> logger,
    EdnsClientSubnetService clientSubnetService = null,
    IForwardedResponseCache responseCache = null,
    InsecureDomainPolicy insecureDomains = null,
    IDnsAccessControlEngine accessControlEngine = null,
    ITrustAnchorStore trustAnchors = null,
    LocalNetworkGuard localNetworkGuard = null
) : IDnsQueryResolver
{
    private string _seenInsecureDomains;

    private readonly IReadOnlyDictionary<
        UpstreamForwarderProtocolEnum,
        IUpstreamForwarderClient
    > _clientsByProtocol = clients.ToDictionary(client => client.Protocol);

    /// <summary>
    ///     This field is the set of definition strings last passed to
    ///     <see cref="ForwarderEndpointCache.Retain" />. It is compared by reference with the
    ///     set of the current forwarder snapshot, so the retain call costs nothing per query.
    /// </summary>
    private IReadOnlySet<string> _retainedDefinitions;

    /// <inheritdoc />
    public async ValueTask<DnsQueryResolution> TryResolveAsync(
        DnsQueryContext context,
        CancellationToken stoppingToken = default
    )
    {
        if (!forwardingOptions.CurrentValue.Enable || context.Request.Questions.Count == 0)
            return DnsQueryResolution.NotHandled;

        // Only a QUERY is forwarded. The dispatcher answers NOTIMP for the opcodes it does not
        // implement and the NOTIFY and UPDATE resolvers claim theirs before this step, so this
        // check is defensive.
        if (context.Request.Opcode != DnsOpcodeEnum.Query)
            return DnsQueryResolution.NotHandled;

        // RFC 1034 §4.3.1: without RD the server answers from local data only.
        if (!context.Request.RecursionDesired)
            return DnsQueryResolution.NotHandled;

        // Forwarding is recursive service (BCP 140, RFC 5358), so it is limited to the clients the
        // recursive resolver serves. Checked before anything is sent or read from the cache.
        bool recursionPermitted = await RecursionPermission.IsPermittedAsync(
            recursiveOptions.CurrentValue,
            accessControlEngine,
            context.RemoteAddress,
            stoppingToken
        );

        if (!recursionPermitted)
            return DnsQueryResolution.NotHandled;

        DnsQuestion question = context.Request.Questions[0];

        FlushCacheWhenInsecureDomainsChanged();

        ForwarderSet set = await forwarderSets.FindForClientAsync(context, stoppingToken);
        IReadOnlyList<string> definitionStrings = set.Definitions;

        await RetainEndpointsAsync(stoppingToken);

        if (definitionStrings.Count == 0)
            return DnsQueryResolution.NotHandled;

        if (set.ZoneName is null)
        {
            DnsQueryResolution local = await (
                localNetworkGuard ?? LocalNetworkGuard.Default
            ).TryResolveAsync(context, stoppingToken);
            if (local.IsHandled)
                return local;
        }

        // A query with no forwarder to send to is not handled even when the cache holds an answer
        // for the set. Checked before the cache lookup, but the candidate list itself is built
        // only on a miss.
        if (!AnySendable(definitionStrings))
        {
            // Builds the list only for its debug lines, which name each skipped forwarder.
            BuildCandidates(definitionStrings);
            return ForwardingFailed(context.Request);
        }

        // The global switch is the master: a zone's own switch can only turn validation off.
        bool validationEnabled =
            recursiveOptions.CurrentValue.EnableDnssecValidation && set.Validates;

        // Built once per query: the ECS option is the same whichever forwarder answers.
        DnsEdnsOption clientSubnetOption = clientSubnetService?.BuildOutboundOption(
            context.RemoteAddress,
            context.Request
        );

        // Only a plain, single-question QUERY is cached: that is all a stub resolver ever sends,
        // and anything else (a NOTIFY or UPDATE that reached here, a multi-question message) has
        // no well-defined "same question" to reuse an answer for.
        ForwardedResponseCacheKey? cacheKey =
            responseCache is not null
            && context.Request.Opcode == DnsOpcodeEnum.Query
            && context.Request.Questions.Count == 1
                ? ForwardedResponseCacheKey.Create(
                    context.Request,
                    SelectSubnet(context.Request, clientSubnetOption, validationEnabled),
                    set.UpstreamKey,
                    validationEnabled
                )
                : null;

        if (
            cacheKey is { Validated: true } validatedKey
            && (responseCache.SharesAnswers || forwardingOptions.CurrentValue.PersistCache)
        )
            cacheKey = validatedKey with { ValidationPolicy = ValidationPolicyFingerprint() };

        if (cacheKey is not { } lookupKey)
            return await AttemptAsync(
                context,
                set,
                clientSubnetOption,
                validationEnabled,
                cacheKey: null,
                stoppingToken
            );

        if (responseCache.TryGet(lookupKey, context.Request) is { } cached)
            return CachedAnswer(context, cached);

        // With the cache off nothing is ever stored, so a follower would wait for a leader and
        // still find nothing. Each query then goes upstream by itself, as it always has.
        if (!forwardingOptions.CurrentValue.EnableCache)
            return await AttemptAsync(
                context,
                set,
                clientSubnetOption,
                validationEnabled,
                lookupKey,
                stoppingToken
            );

        TaskCompletionSource flight = new(TaskCreationOptions.RunContinuationsAsynchronously);

        if (_inFlight.TryAdd(lookupKey, flight.Task))
        {
            // This query is the leader. The entry is removed and the source completed in the
            // finally block on every exit (answer, failure, cancellation), so no follower waits
            // forever and no entry outlives its query. The source is completed, never faulted:
            // followers do not adopt the leader's outcome, they only wake up and look in the cache.
            try
            {
                // The query that stored the answer may have removed its entry between this
                // query's cache lookup and its registration; the second lookup closes that gap.
                if (responseCache.TryGet(lookupKey, context.Request) is { } stored)
                    return CachedAnswer(context, stored);

                if (
                    responseCache.SharesAnswers
                    && await responseCache.TryGetSharedAsync(
                        lookupKey,
                        context.Request,
                        stoppingToken
                    )
                        is { } shared
                    && MatchesCurrentValidationPolicy(lookupKey)
                )
                    return CachedAnswer(context, shared);

                return await AttemptAsync(
                    context,
                    set,
                    clientSubnetOption,
                    validationEnabled,
                    lookupKey,
                    stoppingToken
                );
            }
            finally
            {
                // Remove exactly this entry (key and task), then wake the followers. The answer is
                // in the cache before the entry goes (the leader stores first), so a query arriving
                // after the removal finds it there.
                _inFlight.TryRemove(
                    new KeyValuePair<ForwardedResponseCacheKey, Task>(lookupKey, flight.Task)
                );
                flight.TrySetResult();
            }
        }

        // A follower: an identical query is already on its way upstream. Wait for it with this
        // query's own token, so cancelling this query stops the wait and leaves the leader alone.
        // The follower is answered only from the cache, so it gets exactly the answer a query of
        // its own could have got; when the cache has nothing (the leader failed, was cancelled,
        // got an uncacheable answer, or a Bogus one for a client that set CD) it runs its own
        // attempt, never registered, as if it had arrived alone.
        // The leader may already be gone by now, which the cache lookup below covers too.
        if (_inFlight.TryGetValue(lookupKey, out Task leader))
        {
            Interlocked.Increment(ref _followersWaiting);

            try
            {
                await leader.WaitAsync(stoppingToken);
            }
            finally
            {
                Interlocked.Decrement(ref _followersWaiting);
            }
        }

        if (responseCache.TryGet(lookupKey, context.Request) is { } afterWait)
            return CachedAnswer(context, afterWait);

        return await AttemptAsync(
            context,
            set,
            clientSubnetOption,
            validationEnabled,
            lookupKey,
            stoppingToken
        );
    }

    /// <summary>
    ///     This field is the forwarded queries now on their way upstream, by cache key. The first
    ///     query that misses the cache for a key registers here and every identical query that
    ///     arrives while it runs waits for it instead of sending its own copy. An entry exists
    ///     only while its leader is inside <see cref="TryResolveAsync" /> and is removed on every
    ///     exit of that query.
    /// </summary>
    private readonly ConcurrentDictionary<ForwardedResponseCacheKey, Task> _inFlight = new();

    private int _followersWaiting;

    /// <summary>
    ///     This property is how many queries are now waiting for the query in flight with their
    ///     key. Tests read it to know a follower has reached its wait.
    /// </summary>
    internal int FollowersWaiting => Volatile.Read(ref _followersWaiting);

    /// <summary>
    ///     This property is the number of keys with a query in flight. It is zero whenever no
    ///     query is inside <see cref="TryResolveAsync" />.
    /// </summary>
    internal int InFlightCount => _inFlight.Count;

    /// <summary>
    ///     This method tells whether at least one definition in the set has an address to send to
    ///     now (see <see cref="ForwarderEndpointCache.TryGetSendable" />).
    /// </summary>
    private bool AnySendable(IReadOnlyList<string> definitionStrings)
    {
        foreach (string definitionString in definitionStrings)
        {
            if (endpoints.TryGetSendable(definitionString) is not null)
                return true;
        }

        return false;
    }

    /// <summary>
    ///     This method returns the definitions of the set that can be sent to now, in the set's
    ///     order. A definition with no usable address (unparseable, or a host name whose lookup has
    ///     not finished) is skipped and logged at debug level.
    /// </summary>
    private List<UpstreamForwarderDefinition> BuildCandidates(
        IReadOnlyList<string> definitionStrings
    )
    {
        List<UpstreamForwarderDefinition> candidates = [];

        foreach (string definitionString in definitionStrings)
        {
            // Null: unparseable, or a host name whose lookup has not finished. The forwarder is
            // skipped for this query, and the next one is tried.
            UpstreamForwarderDefinition definition = endpoints.TryGetSendable(definitionString);

            if (definition is null)
                logger.LogDebug(
                    "Skipping forwarder '{Definition}' for this query: no usable endpoint.",
                    definitionString
                );
            else
                candidates.Add(definition);
        }

        return candidates;
    }

    /// <summary>
    ///     This method sends the query upstream: it orders the forwarders, builds the outbound
    ///     request and accepts one usable reply under the chosen strategy. It runs
    ///     for a cache miss only, so a cache hit does none of this work. When every forwarder has
    ///     failed it serves a stale cached answer if allowed, then applies the proxy failure policy.
    /// </summary>
    /// <param name="context">The query.</param>
    /// <param name="set">The forwarder set chosen for the query.</param>
    /// <param name="clientSubnetOption">The ECS option built for this client, or <see langword="null" />.</param>
    /// <param name="validationEnabled">Whether this server validates the answer.</param>
    /// <param name="cacheKey">
    ///     The cache key an accepted answer is stored under, or <see langword="null" /> when the
    ///     query is not cached.
    /// </param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    private async ValueTask<DnsQueryResolution> AttemptAsync(
        DnsQueryContext context,
        ForwarderSet set,
        DnsEdnsOption clientSubnetOption,
        bool validationEnabled,
        ForwardedResponseCacheKey? cacheKey,
        CancellationToken stoppingToken
    )
    {
        DnsQuestion question = context.Request.Questions[0];
        IReadOnlyList<string> definitionStrings = set.Definitions;

        List<UpstreamForwarderDefinition> candidates = BuildCandidates(definitionStrings);

        if (candidates.Count == 0)
            return ForwardingFailed(context.Request);

        ForwarderFailoverStrategyEnum strategy = forwardingOptions.CurrentValue.FailoverStrategy;
        IReadOnlyList<UpstreamForwarderDefinition> ordered = strategy switch
        {
            ForwarderFailoverStrategyEnum.HealthCheckedRoundRobin => healthTracker.OrderForAttempt(
                candidates
            ),
            ForwarderFailoverStrategyEnum.FastestResponse => healthTracker.OrderByLatency(
                candidates
            ),
            _ => candidates,
        };
        bool parallel = strategy == ForwarderFailoverStrategyEnum.Parallel && ordered.Count > 1;

        // A fresh message for the upstream hop. context.Request is shared with the resolvers this
        // dispatch may still fall through to, and the pipeline signs the reply from its TSIG, so
        // it is never changed or sent.
        DnsMessage outboundRequest = BuildOutboundRequest(
            context.Request,
            clientSubnetOption,
            validationEnabled
        );

        TimedReply? accepted = null;
        bool isSecure = false;
        await foreach (
            TimedReply reply in RepliesAsync(ordered, outboundRequest, parallel, stoppingToken)
        )
        {
            var (definition, response, _) = reply;
            response.Id = context.Request.Id;
            if (!validationEnabled)
            {
                accepted = reply;
                break;
            }

            // Settings can change while the upstream or validator is answering. If the key
            // no longer describes the active policy, only the current caller gets the answer.
            if (cacheKey is { } validatingKey && !MatchesCurrentValidationPolicy(validatingKey))
                cacheKey = null;
            DnssecValidationStateEnum state = await ValidateAsync(
                question,
                response,
                new ForwarderDnssecRecordFetcher(
                    // Start chain lookups with the responsive server, even when the first
                    // configured server is still waiting for its timeout.
                    parallel
                        ? ordered
                            .OrderByDescending(candidate => ReferenceEquals(candidate, definition))
                            .ToArray()
                        : ordered,
                    definitionStrings,
                    _clientsByProtocol,
                    healthTracker,
                    responseCache,
                    forwardingOptions,
                    logger
                )
                {
                    UpstreamKey = set.UpstreamKey,
                },
                stoppingToken
            );

            stoppingToken.ThrowIfCancellationRequested();
            if (state == DnssecValidationStateEnum.Bogus)
            {
                // RFC 4035 §3.2.2: a client that set CD wants the data even when it does not
                // validate. It is returned without AD and not cached, so a client without CD
                // asking for the same name never sees it.
                if (context.Request.CheckingDisabled)
                {
                    accepted = reply;
                    cacheKey = null;
                    break;
                }

                healthTracker.RecordResult(definition, succeeded: false);
                logger.LogWarning(
                    "Forwarder '{Definition}' returned a Bogus (DNSSEC-invalid) answer for {Name}; treating it as a failed attempt.",
                    definition.OriginalDefinitionString,
                    question.Name
                );
                continue;
            }

            accepted = reply;
            isSecure = state == DnssecValidationStateEnum.Secure;
            break;
        }

        // Leaving the loop cancels competing requests before any shared-cache write.
        stoppingToken.ThrowIfCancellationRequested();
        if (accepted is { } winner)
        {
            healthTracker.RecordResponse(winner.Definition, winner.Elapsed);
            return await AnswerAsync(
                context,
                set,
                winner.Definition,
                cacheKey,
                winner.Response,
                isSecure,
                stoppingToken
            );
        }

        // Every forwarder failed. RFC 8767: an expired answer inside the serve-stale window is
        // better than none.
        if (
            cacheKey is { } staleKey
            && responseCache.TryGetStale(staleKey, context.Request) is { } stale
        )
        {
            logger.LogDebug(
                "Every forwarder failed for {Name}; serving a stale cached answer.",
                question.Name
            );
            return CachedAnswer(context, stale);
        }

        return ForwardingFailed(context.Request);
    }

    // The next resolver performs direct iteration. Once a nonempty set is selected,
    // a proxy outage or incompatible stored definition must not send the question there.
    private DnsQueryResolution ForwardingFailed(DnsMessage request) =>
        endpoints.UsesProxy
            ? DnsQueryResolution.Handled(
                ForwardedResponseShaper.Shape(
                    new DnsMessage
                    {
                        Opcode = request.Opcode,
                        ResponseCode = DnsResponseCodeEnum.ServerFailure,
                    },
                    request,
                    isSecure: false,
                    newTtl: null
                )
            )
            : DnsQueryResolution.NotHandled;

    /// <summary>
    ///     A candidate response and its transport time. Validation time does not belong
    ///     to the server and a rejected response must never earn a successful measurement.
    /// </summary>
    private readonly record struct TimedReply(
        UpstreamForwarderDefinition Definition,
        DnsMessage Response,
        TimeSpan Elapsed
    );

    /// <summary>
    ///     Yield replies one at a time so only the caller validates, caches and records a winner.
    ///     A rejected reply leaves the remaining attempts available for validation.
    /// </summary>
    private async IAsyncEnumerable<TimedReply> RepliesAsync(
        IReadOnlyList<UpstreamForwarderDefinition> ordered,
        DnsMessage request,
        bool parallel,
        [EnumeratorCancellation] CancellationToken stoppingToken
    )
    {
        if (!parallel)
        {
            foreach (UpstreamForwarderDefinition definition in ordered)
            {
                stoppingToken.ThrowIfCancellationRequested();
                TimedReply? reply = await SendAsync(definition, request, stoppingToken);
                stoppingToken.ThrowIfCancellationRequested();
                if (reply is { } candidate)
                    yield return candidate;
            }
            yield break;
        }

        using CancellationTokenSource race = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken
        );
        try
        {
            var attempts = ordered
                .Select(definition => SendAsync(definition, request, race.Token).AsTask())
                .ToArray();
            await foreach (var completed in Task.WhenEach(attempts).WithCancellation(stoppingToken))
            {
                stoppingToken.ThrowIfCancellationRequested();
                TimedReply? reply = await completed;
                if (reply is { } candidate)
                    yield return candidate;
            }
        }
        finally
        {
            // Disposing the enumerator stops outstanding sends as soon as a winner is accepted.
            race.Cancel();
        }
    }

    /// <summary>
    ///     Time a single transport attempt. A cancelled race says nothing about server health.
    ///     Only NOERROR and NXDOMAIN are answers (RFC 1035 §4.1.1).
    /// </summary>
    private async ValueTask<TimedReply?> SendAsync(
        UpstreamForwarderDefinition definition,
        DnsMessage request,
        CancellationToken stoppingToken
    )
    {
        if (
            !_clientsByProtocol.TryGetValue(
                definition.Protocol,
                out IUpstreamForwarderClient client
            )
        )
            return null;

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken
        );
        timeout.CancelAfter(forwardingOptions.CurrentValue.PerForwarderTimeout);
        long started = healthTracker.StartMeasurement();
        DnsMessage response;
        try
        {
            response = await client.ForwardAsync(definition, request, timeout.Token);
        }
        catch (Exception exception)
        {
            if (stoppingToken.IsCancellationRequested)
                return null;
            healthTracker.RecordResult(definition, succeeded: false);
            logger.LogDebug(
                exception,
                "Forwarder '{Definition}' failed to answer a query for {Name}.",
                definition.OriginalDefinitionString,
                request.Questions[0].Name
            );
            return null;
        }

        if (stoppingToken.IsCancellationRequested)
            return null;
        if (
            response.ResponseCode
            is not (DnsResponseCodeEnum.NoError or DnsResponseCodeEnum.NxDomain)
        )
        {
            healthTracker.RecordResult(definition, succeeded: false);
            logger.LogDebug(
                "Forwarder '{Definition}' answered {ResponseCode} for {Name}.",
                definition.OriginalDefinitionString,
                response.ResponseCode,
                request.Questions[0].Name
            );
            return null;
        }
        return new TimedReply(definition, response, healthTracker.ElapsedSince(started));
    }

    /// <summary>Records a local, shared or stale cache hit as the source of this reply.</summary>
    private DnsQueryResolution CachedAnswer(DnsQueryContext context, DnsMessage response)
    {
        context.Outcome.SetSource(DnsAnswerSourceEnum.Cache);
        return DnsQueryResolution.Handled(
            (localNetworkGuard ?? LocalNetworkGuard.Default).FilterUpstreamAnswer(context, response)
        );
    }

    /// <summary>
    ///     Caches an accepted upstream answer when it is cacheable, then shapes the reply for the
    ///     client and records the selected forwarder. The cache takes a copy of the answer as
    ///     received, so what one client's reply drops or changes never reaches the next.
    /// </summary>
    private async ValueTask<DnsQueryResolution> AnswerAsync(
        DnsQueryContext context,
        ForwarderSet set,
        UpstreamForwarderDefinition definition,
        ForwardedResponseCacheKey? cacheKey,
        DnsMessage response,
        bool isSecure,
        CancellationToken stoppingToken
    )
    {
        if (cacheKey is { } key && MatchesCurrentValidationPolicy(key))
            await responseCache.StoreAsync(key, response, isSecure, stoppingToken);

        DnsMessage reply = ForwardedResponseShaper.Shape(
            response,
            context.Request,
            isSecure,
            _ => null
        );
        context.Outcome.SetSource(
            DnsAnswerSourceEnum.Forwarder,
            set.GetUpstreamName(definition.OriginalDefinitionString)
        );
        return DnsQueryResolution.Handled(
            (localNetworkGuard ?? LocalNetworkGuard.Default).FilterUpstreamAnswer(context, reply)
        );
    }

    // A validated entry belongs to the root trust anchors and negative trust anchors
    // effective during validation, including keys accepted through rollover.
    private string ValidationPolicyFingerprint()
    {
        string anchors = string.Join(
            ';',
            (
                trustAnchors?.GetValidAnchors()
                ?? RootTrustAnchors.Resolve(recursiveOptions.CurrentValue)
            )
                .Select(anchor =>
                    FormattableString.Invariant(
                        $"{anchor.KeyTag}/{(int)anchor.Algorithm}/{anchor.DigestType}/{Convert.ToHexString(anchor.Digest)}"
                    )
                )
                .Order(StringComparer.Ordinal)
        );
        return anchors + "|" + insecureDomains?.Fingerprint;
    }

    private bool MatchesCurrentValidationPolicy(ForwardedResponseCacheKey key) =>
        key.ValidationPolicy is null || key.ValidationPolicy == ValidationPolicyFingerprint();

    /// <summary>
    ///     This method empties the response cache when the Insecure domain list differs from the
    ///     one the last query saw. Entries store whether an answer was Secure (and so gets AD), and
    ///     the list decides that, so an entry made under another list must not be replayed. The
    ///     first query only records the list.
    /// </summary>
    private void FlushCacheWhenInsecureDomainsChanged()
    {
        if (insecureDomains is null || responseCache is null)
            return;

        string current = insecureDomains.Fingerprint;
        string previous = Interlocked.Exchange(ref _seenInsecureDomains, current);

        if (previous is not null && previous != current)
            responseCache.Flush();
    }

    /// <summary>
    ///     This method tells <see cref="ForwarderEndpointCache" /> to drop the definitions that
    ///     are no longer configured, whenever the forwarder snapshot has been replaced. The set
    ///     instance is the same until then, so the comparison is a reference check.
    /// </summary>
    private async ValueTask RetainEndpointsAsync(CancellationToken stoppingToken)
    {
        IReadOnlySet<string> all = await forwarderSets.GetAllDefinitionsAsync(stoppingToken);

        if (ReferenceEquals(Volatile.Read(ref _retainedDefinitions), all))
            return;

        Volatile.Write(ref _retainedDefinitions, all);
        endpoints.Retain(all);
    }

    /// <summary>
    ///     This method validates a forwarded response with <see cref="IDnssecValidator" />, first
    ///     turning it into the <see cref="IterativeResolutionResult" /> shape the validator expects
    ///     (see <see cref="BuildResult" />). A response code other than
    ///     <see cref="DnsResponseCodeEnum.NoError" /> or <see cref="DnsResponseCodeEnum.NxDomain" />
    ///     has nothing to validate and is treated as <see cref="DnssecValidationStateEnum.Insecure" />,
    ///     so it is returned as received. So is an ANY query, whose answer is a mix of types that
    ///     the validator does not check as one RRset.
    /// </summary>
    /// <param name="question">The client's question.</param>
    /// <param name="response">The forwarder's answer.</param>
    /// <param name="fetcher">Supplies the DS and DNSKEY records of the chain of trust.</param>
    /// <param name="stoppingToken">The token used to observe cancellation of the operation.</param>
    private async Task<DnssecValidationStateEnum> ValidateAsync(
        DnsQuestion question,
        DnsMessage response,
        IDnssecRecordFetcher fetcher,
        CancellationToken stoppingToken
    )
    {
        if (
            response.ResponseCode
                is not (DnsResponseCodeEnum.NoError or DnsResponseCodeEnum.NxDomain)
            || question.Type == DnsResourceRecordTypeEnum.Any
        )
            return DnssecValidationStateEnum.Insecure;

        IterativeResolutionResult result = BuildResult(question, response);
        QueryBudget budget = new(recursiveOptions.CurrentValue);

        DnssecValidationResult validation = await dnssecValidator.ValidateAsync(
            question.Name,
            question.Type,
            question.Class,
            result,
            budget,
            stoppingToken,
            fetcher
        );

        return validation.State;
    }

    /// <summary>
    ///     This method builds the query sent to an upstream forwarder: a new message made for this
    ///     hop, not a relay of the client's. The header keeps the client's ID (the forwarder client
    ///     may replace it), opcode and RD bit, and the questions are copied. CD is set when this
    ///     server validates (RFC 6840 §5.9: a validating resolver sets CD upstream, so the upstream
    ///     returns the data and its signatures even when its own validation fails) and otherwise
    ///     follows the client's CD bit.
    ///     <para>
    ///         An OPT record is added when the client sent EDNS, when validation is on, or when an
    ///         ECS option was built (RFC 6891 §6.1.1: the OPT record is per hop, so it is rebuilt
    ///         and never copied). It keeps the client's payload size and DO bit, with DO always
    ///         set when validating, and carries ECS as its only option. The client's cookie
    ///         (RFC 7873, a client-server pair), padding, NSID and every other option belong to
    ///         the client-to-server hop and are never relayed. The client's own ECS option is
    ///         relayed only when validating without an ECS service, as the validating query has
    ///         always done. The TSIG record is never sent: its MAC covers the request ID and this
    ///         server's key, which the upstream cannot check, and forwarding it would leak the
    ///         key name.
    ///     </para>
    /// </summary>
    /// <param name="clientRequest">The client's request, which is not changed.</param>
    /// <param name="clientSubnetOption">
    ///     The ECS option built for this client, or <see langword="null" /> when there is none.
    /// </param>
    /// <param name="validating">Whether this server validates the answer.</param>
    private static DnsMessage BuildOutboundRequest(
        DnsMessage clientRequest,
        DnsEdnsOption clientSubnetOption,
        bool validating
    )
    {
        DnsMessage outbound = new()
        {
            Id = clientRequest.Id,
            Opcode = clientRequest.Opcode,
            RecursionDesired = clientRequest.RecursionDesired,
            CheckingDisabled = validating || clientRequest.CheckingDisabled,
        };
        outbound.Questions.AddRange(clientRequest.Questions);

        DnsEdnsOption subnet = SelectSubnet(clientRequest, clientSubnetOption, validating);

        if (!validating && clientRequest.Edns is null && subnet is null)
            return outbound;

        outbound.Edns = new DnsEdnsOptions(
            0,
            clientRequest.Edns is { RequestorPayloadSize: > 0 } edns
                ? edns.RequestorPayloadSize
                : DnsQueryDispatcher.DefaultUdpPayloadSizeOctets,
            validating || clientRequest.Edns?.DnssecOk == true,
            subnet is null ? [] : [subnet]
        );

        return outbound;
    }

    /// <summary>
    ///     This method picks the ECS option the upstream query carries: the one built for this
    ///     client, or, when validating without one, the client's own. The cache key and
    ///     <see cref="BuildOutboundRequest" /> both use it, so the key always names the subnet the
    ///     upstream was actually asked with.
    /// </summary>
    /// <param name="clientRequest">The client's request.</param>
    /// <param name="clientSubnetOption">The ECS option built for this client, or <see langword="null" />.</param>
    /// <param name="validating">Whether this server validates the answer.</param>
    private static DnsEdnsOption SelectSubnet(
        DnsMessage clientRequest,
        DnsEdnsOption clientSubnetOption,
        bool validating
    ) =>
        clientSubnetOption
        ?? (
            validating
                ? clientRequest.Edns?.Options.FirstOrDefault(option =>
                    option.Code == (ushort)EdnsOptionCodeEnum.ClientSubnet
                )
                : null
        );

    /// <summary>
    ///     This method turns a forwarded response into the shape <see cref="IDnssecValidator" />
    ///     expects, the way the iterative engine would have built it.
    ///     <list type="bullet">
    ///         <item>
    ///             The CNAME chain is followed from the queried name through the answer section,
    ///             one <see cref="CnameChainHop" /> per link with the RRSIGs the answer holds for
    ///             it. The hop's zone is left empty: the validator takes it from the RRSIG signer
    ///             or walks the delegations itself.
    ///         </item>
    ///         <item>
    ///             A positive answer is the chain plus the records of the queried type owned by
    ///             the end of the chain. Its DNSSEC records are the RRSIGs over that RRset and the
    ///             authority section's NSEC and NSEC3 records with their RRSIGs, which prove that a
    ///             wildcard expansion had no closer match (RFC 4035 §5.3.4, RFC 5155 §8.8).
    ///         </item>
    ///         <item>
    ///             Without such records the answer is negative for the end of the chain: NXDOMAIN
    ///             for that response code, otherwise NODATA. Its SOA and proof are the authority
    ///             section's SOA, NSEC, NSEC3 and RRSIG records.
    ///         </item>
    ///     </list>
    ///     No zone cuts are known, so the validator starts any unsigned-answer walk at the root.
    /// </summary>
    internal static IterativeResolutionResult BuildResult(DnsQuestion question, DnsMessage response)
    {
        DnsName end = question.Name;
        List<DnsResourceRecord> chain = [];
        List<CnameChainHop> hops = [];

        // A name seen twice is a loop; the validator rejects the chain it can build.
        HashSet<DnsName> seen = [end];

        while (question.Type != DnsResourceRecordTypeEnum.Cname)
        {
            DnsResourceRecord cname = response.Answers.FirstOrDefault(record =>
                record.Type == DnsResourceRecordTypeEnum.Cname && record.Name == end
            );

            if (
                cname is null
                || DnsRecordDataCodecRegistry.Decode(cname.Type, cname.Data)
                    is not CnameRecordData cnameData
                || !seen.Add(cnameData.Target)
            )
                break;

            chain.Add(cname);
            hops.Add(
                new CnameChainHop(
                    cname,
                    SignaturesOver(response.Answers, end, DnsResourceRecordTypeEnum.Cname),
                    null
                )
            );
            end = cnameData.Target;
        }

        List<DnsResourceRecord> terminal =
        [
            .. response.Answers.Where(record => record.Type == question.Type && record.Name == end),
        ];

        if (response.ResponseCode == DnsResponseCodeEnum.NoError && terminal.Count > 0)
            return new IterativeResolutionResult(
                RecursiveResolutionStatusEnum.Success,
                [.. chain, .. terminal],
                [
                    .. SignaturesOver(response.Answers, end, question.Type),
                    .. response.AuthorityRecords.Where(IsProof),
                ],
                null,
                [],
                hops
            );

        return new IterativeResolutionResult(
            response.ResponseCode == DnsResponseCodeEnum.NxDomain
                ? RecursiveResolutionStatusEnum.NxDomain
                : RecursiveResolutionStatusEnum.NoData,
            [],
            [
                .. response.AuthorityRecords.Where(record =>
                    record.Type
                        is DnsResourceRecordTypeEnum.RrSig
                            or DnsResourceRecordTypeEnum.Nsec
                            or DnsResourceRecordTypeEnum.Nsec3
                ),
            ],
            response.AuthorityRecords.FirstOrDefault(record =>
                record.Type == DnsResourceRecordTypeEnum.Soa
            ),
            [],
            hops
        );
    }

    /// <summary>
    ///     This method picks the RRSIG records in <paramref name="records" /> that are owned by
    ///     <paramref name="owner" /> and cover <paramref name="coveredType" />.
    /// </summary>
    private static List<DnsResourceRecord> SignaturesOver(
        IEnumerable<DnsResourceRecord> records,
        DnsName owner,
        DnsResourceRecordTypeEnum coveredType
    ) =>
        [
            .. records.Where(record =>
                record.Type == DnsResourceRecordTypeEnum.RrSig
                && record.Name == owner
                && DnsRecordDataCodecRegistry.Decode(record.Type, record.Data)
                    is RrSigRecordData signature
                && signature.TypeCovered == coveredType
            ),
        ];

    /// <summary>
    ///     This method tells whether a record is an NSEC or NSEC3 record, or an RRSIG covering
    ///     one: the records of a denial or wildcard proof.
    /// </summary>
    private static bool IsProof(DnsResourceRecord record) =>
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
