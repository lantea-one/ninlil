using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ninlil.Dns.Common.Enum;
using Ninlil.Dns.Common.Net;
using Ninlil.Dns.Common.Wire;
using Ninlil.Dns.Common.Wire.Records;
using Ninlil.Dns.Data.Abstractions.Entity;
using Ninlil.Dns.Data.Abstractions.Repository;
using Ninlil.Dns.Server.Core.ClientIdentity;
using Ninlil.Dns.Server.Core.Filtering;
using Ninlil.Dns.Server.Core.Resolution;

// Define our namespace.
namespace Ninlil.Dns.Server.Filtering;

/// <summary>
///     This class implements <see cref="IDnsFilterEngine" />: it works out which
///     <see cref="DnsFilterListEntity" /> lists apply to a client and checks the client address,
///     the queried name, or the answer (CNAME targets and A/AAAA addresses) against them.
///     <see cref="Ninlil.Dns.Server.Core.Pipeline.DnsQueryProcessingPipeline" /> calls it at
///     several points in the query path (see that class). Groups, assignments, lists, entries
///     and registered clients come from in-memory copies that
///     <see cref="DnsFilterConfigurationCache" /> and <see cref="DnsClientDirectory" /> keep
///     current, so a check opens no database scope while those copies are fresh (see those classes
///     for how a change reaches them). Compiled patterns are cached here.
///     <para>
///         <strong>Which lists apply.</strong> A client that matches one or more non-default
///         <see cref="DnsClientGroupEntity" /> groups gets the union of those groups' lists; the
///         default group's lists apply only when no group matches. A group matches by a CIDR
///         row containing the client address, by a ClientID row, or through the
///         client registry: when an <see cref="IClientIdentityResolver" /> is available, the
///         address is resolved to a client identifier and looked up in
///         <see cref="DnsClientDirectory" />, and an enabled <see cref="DnsClientEntity" />
///         adds its enabled <see cref="DnsClientEntity.ClientGroupId" /> group. That client's
///         direct <see cref="DnsClientListAssignmentEntity" /> rows are added as well, whether or
///         not it contributed a group (see <see cref="ResolveApplicableListsAsync" />). Every list
///         marked <see cref="DnsFilterListEntity.AppliesToAllClients" /> applies to all clients
///         on top of that. The resolver and the directory are optional; without them only CIDR
///         and ClientID matching apply.
///     </para>
///     <para>
///         <strong>Domain entries.</strong> A <see cref="DnsFilterEntryKindEnum.Domain" /> entry
///         covers the name and every subdomain (<c>example.com</c> also matches
///         <c>www.example.com</c>), the usual ad-blocker convention. A domain list may also hold
///         <see cref="DnsFilterEntryKindEnum.Wildcard" /> globs and
///         <see cref="DnsFilterEntryKindEnum.Regex" /> .NET regular expressions, matched against
///         the full queried name. Plain domain entries are looked up in a hash set per list (see
///         <see cref="DnsFilterListIndex" />), which gives the same answer as comparing every
///         entry. Globs are turned into anchored regexes, so one engine with one
///         timeout handles both. The index validates each pattern once, when the list is loaded
///         (see <see cref="DnsFilterListIndex.Build" />), and builds its linear-time regex the
///         first time a query needs it (see <see cref="DnsFilterLinearMatcher" />); every later
///         query reuses it. Patterns compile with <see cref="RegexOptions.NonBacktracking" />, which
///         runs in linear time, so a pathological pattern such as <c>^(a+)+$</c> cannot stall
///         query answering and never times out. A pattern that engine cannot run (backreferences,
///         lookarounds, atomic groups) falls back to the backtracking engine and
///         <see cref="RegexMatchTimeout" />; a timeout there counts as no match and is logged.
///     </para>
///     <para>
///         <strong>Exceptions and precedence.</strong> An adblock <c>@@</c> exception only cancels
///         matches in its own list (see <see cref="FindListDomainMatch" />). When a block list and an
///         allow list both match, <see cref="DnsFilterOptions.Precedence" /> decides.
///     </para>
/// </summary>
/// <param name="cache">The in-memory groups, assignments, lists and list entries.</param>
/// <param name="options">
///     The <see cref="DnsFilterOptions.Enable" /> switch, block-response mode, precedence and
///     CNAME-cloaking setting, read live through <see cref="IOptionsMonitor{TOptions}" /> rather
///     than <see cref="IOptions{TOptions}" />, so a <c>FilteringSettingsController.Patch</c>
///     applies to the next check without a restart.
/// </param>
/// <param name="logger">The logger this engine records regex timeouts and compile failures to.</param>
/// <param name="clientIdentityResolver">
///     The optional resolver that maps a query's source address to a client identifier, for the
///     client-registry path described in the class summary. <see langword="null" /> (the
///     default) skips that path.
/// </param>
/// <param name="clientDirectory">
///     The optional in-memory lookup from a client identifier to the registered client.
///     <see langword="null" /> (the default) skips the client-registry path.
/// </param>
/// <param name="timeProvider">The clock that determines when a filtering pause expires.</param>
public sealed class DnsFilterEngine(
    DnsFilterConfigurationCache cache,
    IOptionsMonitor<DnsFilterOptions> options,
    ILogger<DnsFilterEngine> logger,
    IClientIdentityResolver clientIdentityResolver = null,
    DnsClientDirectory clientDirectory = null,
    TimeProvider timeProvider = null
) : IDnsFilterEngine
{
    /// <summary>
    ///     This field bounds how long one match may run on the backtracking fallback (see the class summary). The linear engine needs no bound.
    /// </summary>
    private static readonly TimeSpan RegexMatchTimeout = TimeSpan.FromMilliseconds(250);

    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    private bool DomainFilteringActive(DnsFilterOptions settings)
    {
        return settings.Enable
            && (settings.PausedUntilUtc is not { } until || clock.GetUtcNow() >= until);
    }

    /// <inheritdoc />
    public async ValueTask<DnsFilterDecision> EvaluateClientAsync(
        IPAddress remoteAddress,
        CancellationToken stoppingToken = default,
        string clientId = null
    )
    {
        if (!options.CurrentValue.Enable)
            return DnsFilterDecision.Allowed;

        IReadOnlyList<DnsFilterList> lists = await ResolveApplicableListsAsync(
            remoteAddress,
            clientId,
            DnsFilterListKindEnum.ClientSource,
            stoppingToken
        );

        return await EvaluateNetworkListsAsync(
            lists,
            remoteAddress,
            DnsFilterMatchKindEnum.ClientSource,
            stoppingToken
        );
    }

    /// <inheritdoc />
    public DnsMessage TryBuildQueryTypeResponse(DnsMessage request)
    {
        DnsFilterOptions settings = options.CurrentValue;
        if (
            settings.BlockedQueryTypes is not { Length: > 0 } types
            || !DomainFilteringActive(settings)
        )
            return null;

        // Leave non-query operations and protocol errors to the normal dispatch path.
        if (
            request.IsResponse
            || request.Opcode != DnsOpcodeEnum.Query
            || request.Edns is { Version: > 0 }
            || request.Questions is not [{ Class: DnsClassEnum.Internet } question]
            || Array.IndexOf(types, question.Type) < 0
            || !DnsFilterOptions.IsBlockableQueryType(question.Type)
        )
            return null;

        // RFC 2308 §2.2: only this type is unavailable. NXDOMAIN would deny every
        // other type at the same name, including A when the operator blocks AAAA.
        return BuildPolicyResponse(request, settings, DnsFilterBlockResponseModeEnum.NoData);
    }

    /// <inheritdoc />
    public ValueTask<DnsFilterDecision> EvaluateDomainAsync(
        DnsName queriedName,
        IPAddress remoteAddress,
        CancellationToken stoppingToken = default,
        string clientId = null
    ) =>
        DomainFilteringActive(options.CurrentValue)
            ? EvaluateDomainListsAsync(
                queriedName,
                remoteAddress,
                clientId,
                false,
                null,
                stoppingToken
            )
            : ValueTask.FromResult(DnsFilterDecision.Allowed);

    /// <inheritdoc />
    public async ValueTask<DnsDomainExplanation> ExplainDomainAsync(
        DnsName name,
        IPAddress client,
        string clientId,
        bool allLists,
        CancellationToken stoppingToken = default
    )
    {
        bool enabled = DomainFilteringActive(options.CurrentValue);
        List<DnsDomainListMatch> matches = [];
        DnsFilterDecision decision = await EvaluateDomainListsAsync(
            name,
            client,
            clientId,
            allLists,
            matches,
            stoppingToken
        );
        return new DnsDomainExplanation(enabled && decision.IsDenied, enabled, matches);
    }

    private async ValueTask<DnsFilterDecision> EvaluateDomainListsAsync(
        DnsName queriedName,
        IPAddress remoteAddress,
        string clientId,
        bool allLists,
        List<DnsDomainListMatch> matches,
        CancellationToken stoppingToken
    )
    {
        IEnumerable<DnsFilterList> lists;
        if (allLists)
        {
            DnsFilterConfiguration configuration = await cache.GetConfigurationAsync(stoppingToken);
            lists = configuration.Lists.Values.Where(list =>
                list.Kind == DnsFilterListKindEnum.Domain
            );
        }
        else
        {
            lists = await ResolveApplicableListsAsync(
                remoteAddress,
                clientId,
                DnsFilterListKindEnum.Domain,
                stoppingToken
            );
        }

        string queriedPresentation = NormalizeDomain(queriedName.ToString());
        DnsFilterList blockList = null;
        string matchedRule = null;
        bool allowMatch = false;

        foreach (DnsFilterList list in lists)
        {
            DnsFilterListIndex entries = await cache.GetEntriesAsync(list, stoppingToken);
            string rule = FindListDomainRule(queriedPresentation, entries, out bool cancelled);

            if (rule is null)
                continue;

            matches?.Add(new DnsDomainListMatch(list.Id, list.Name, list.Action, rule, cancelled));
            if (cancelled)
                continue;

            if (list.Action != DnsFilterListActionEnum.Block)
                allowMatch = true;
            else if (blockList is null)
            {
                blockList = list;
                matchedRule = rule;
            }
        }

        return BlockWins(blockList, allowMatch)
            ? DnsFilterDecision.Denied(
                DnsFilterMatchKindEnum.DomainList,
                blockList.Id,
                blockList.Name,
                matchedRule,
                "a domain filter list"
            )
            : DnsFilterDecision.Allowed;
    }

    /// <summary>
    ///     This method returns a list's matching ordinary entry unless an exception entry
    ///     (<see cref="DnsFilterListEntryEntity.IsException" />) in the same list also matches.
    ///     An exception cancels only its own list's match before block and allow precedence.
    ///     Treating it as an allow list would let one subscribed list unblock names another
    ///     list blocks.
    /// </summary>
    private string FindListDomainMatch(string queriedPresentation, DnsFilterListIndex entries)
    {
        string rule = FindListDomainRule(queriedPresentation, entries, out bool cancelled);
        return cancelled ? null : rule;
    }

    private string FindListDomainRule(
        string queriedPresentation,
        DnsFilterListIndex entries,
        out bool cancelledByException
    )
    {
        string rule = FindDomainEntry(queriedPresentation, entries, isException: false);
        cancelledByException =
            rule is not null
            && FindDomainEntry(queriedPresentation, entries, isException: true) is not null;
        return rule;
    }

    /// <summary>
    ///     This method finds the ordinary entry (or, with <paramref name="isException" />,
    ///     the exception entry) of a list that covers a name. It checks hashed plain entries
    ///     first, then wildcard and regex candidates from the trigram index
    ///     (<see cref="DnsFilterListIndex.TryMatchPattern{TState}" />). A candidate whose required
    ///     literal is absent cannot match (<see cref="DnsFilterPatternEntry.CanMatch" />).
    ///     The regex decides every remaining candidate.
    /// </summary>
    private string FindDomainEntry(
        string queriedPresentation,
        DnsFilterListIndex entries,
        bool isException
    )
    {
        if (entries.TryMatchDomain(queriedPresentation, isException, out string rule))
            return rule;

        // The index offers only the patterns whose trigram the name contains, plus those with
        // no literal; the literal test and the regex still decide each one offered.
        return entries.TryMatchPattern(
            queriedPresentation,
            isException,
            (Engine: this, Name: queriedPresentation),
            static (pattern, nameIsAscii, state) =>
                pattern.CanMatch(state.Name, nameIsAscii)
                && state.Engine.MatchesPatternEntry(state.Name, pattern),
            out DnsFilterPatternEntry entry
        )
            ? entry.Value
            : null;
    }

    /// <summary>
    ///     This method checks whether the first block match wins after all applicable lists
    ///     have had the chance to allow the query.
    /// </summary>
    private bool BlockWins(DnsFilterList blockList, bool allowMatch) =>
        blockList is not null
        && (
            !allowMatch || options.CurrentValue.Precedence == DnsFilterListPrecedenceEnum.BlockWins
        );

    /// <inheritdoc />
    public async ValueTask<DnsFilterDecision> EvaluateResponseAsync(
        DnsMessage response,
        IPAddress remoteAddress,
        CancellationToken stoppingToken = default,
        string clientId = null
    )
    {
        if (!DomainFilteringActive(options.CurrentValue))
            return DnsFilterDecision.Allowed;

        DnsFilterDecision cnameDecision = await EvaluateCnameTargetsAsync(
            response,
            remoteAddress,
            clientId,
            stoppingToken
        );

        if (cnameDecision.IsDenied)
            return cnameDecision;

        IReadOnlyList<DnsFilterList> lists = await ResolveApplicableListsAsync(
            remoteAddress,
            clientId,
            DnsFilterListKindEnum.ResponseIp,
            stoppingToken
        );

        if (lists.Count == 0)
            return DnsFilterDecision.Allowed;

        foreach (DnsResourceRecord answer in response.Answers)
        {
            if (answer.Type is not (DnsResourceRecordTypeEnum.A or DnsResourceRecordTypeEnum.Aaaa))
                continue;

            IPAddress address = new(answer.Data);
            DnsFilterDecision decision = await EvaluateNetworkListsAsync(
                lists,
                address,
                DnsFilterMatchKindEnum.ResponseAddress,
                stoppingToken
            );

            if (decision.IsDenied)
                return decision;
        }

        return DnsFilterDecision.Allowed;
    }

    /// <summary>
    ///     This method blocks CNAME cloaking: a tracker hidden behind a first-party name
    ///     (<c>metrics.shop.example</c> CNAME <c>shop.tracker.example</c>) is only visible in the
    ///     answer, never in the question, so the domain check before dispatch cannot see it.
    ///     Every CNAME target in the answer, anywhere in a chain, is checked against the client's
    ///     domain lists as if it had been queried: the same scoping, list exceptions and
    ///     precedence, so an allowed target is let through.
    ///     <para>
    ///         When the queried name is on one of the client's allow lists, the chain is not
    ///         checked: the operator allowed that name, and blocking it for where it points would
    ///         override that choice unless the target were allowed too.
    ///     </para>
    ///     <para>
    ///         Checking the targets is enough to cover the whole chain, since each later record
    ///         in a chain is owned by the previous record's target. A DNAME answer carries a
    ///         synthesized CNAME (RFC 6672 §3.2), so it is covered too.
    ///     </para>
    /// </summary>
    private async Task<DnsFilterDecision> EvaluateCnameTargetsAsync(
        DnsMessage response,
        IPAddress remoteAddress,
        string clientId,
        CancellationToken stoppingToken
    )
    {
        if (!options.CurrentValue.BlockCnameCloaking)
            return DnsFilterDecision.Allowed;

        List<string> targets = [];

        foreach (DnsResourceRecord answer in response.Answers)
        {
            if (answer.Type != DnsResourceRecordTypeEnum.Cname)
                continue;

            string target = TryReadCnameTarget(answer);

            if (target is not null && !targets.Contains(target))
                targets.Add(target);
        }

        // ANAME returns only addresses on the wire. Apply the same policy to the
        // names the authoritative resolver followed to synthesize those addresses.
        foreach (DnsName alias in response.LocalAliasTargets)
        {
            string target = NormalizeDomain(alias.ToString());
            if (!targets.Contains(target))
                targets.Add(target);
        }

        // Most answers carry no aliases and need no list lookups.
        if (targets.Count == 0)
            return DnsFilterDecision.Allowed;

        IReadOnlyList<DnsFilterList> lists = await ResolveApplicableListsAsync(
            remoteAddress,
            clientId,
            DnsFilterListKindEnum.Domain,
            stoppingToken
        );

        if (lists.Count == 0)
            return DnsFilterDecision.Allowed;

        List<(DnsFilterList List, DnsFilterListIndex Entries)> loaded = [];

        // Fetch each list's entries once for the whole chain, not once per target.
        foreach (DnsFilterList list in lists)
            loaded.Add((list, await cache.GetEntriesAsync(list, stoppingToken)));

        if (response.Questions.Count > 0)
        {
            string queried = NormalizeDomain(response.Questions[0].Name.ToString());

            bool queriedNameAllowed = loaded.Any(item =>
                item.List.Action == DnsFilterListActionEnum.Allow
                && FindListDomainMatch(queried, item.Entries) is not null
            );

            if (queriedNameAllowed)
                return DnsFilterDecision.Allowed;
        }

        foreach (string target in targets)
        {
            DnsFilterList blockList = null;
            bool allowMatch = false;

            foreach ((DnsFilterList list, DnsFilterListIndex entries) in loaded)
            {
                if (FindListDomainMatch(target, entries) is null)
                    continue;

                if (list.Action == DnsFilterListActionEnum.Block)
                    blockList ??= list;
                else
                    allowMatch = true;
            }

            if (BlockWins(blockList, allowMatch))
                return DnsFilterDecision.Denied(
                    DnsFilterMatchKindEnum.CnameTarget,
                    blockList.Id,
                    blockList.Name,
                    target,
                    response.LocalAliasTargets.Count > 0
                        ? $"a domain filter list (via alias target {target})"
                        : $"a domain filter list (via CNAME target {target})"
                );
        }

        return DnsFilterDecision.Allowed;
    }

    /// <summary>
    ///     This method reads a CNAME record's target as a normalized name, or
    ///     <see langword="null" /> when its data is malformed, so a bad record in an upstream answer
    ///     cannot make filtering throw.
    /// </summary>
    private static string TryReadCnameTarget(DnsResourceRecord record)
    {
        try
        {
            CnameRecordData data = (CnameRecordData)
                DnsRecordDataCodecRegistry.Decode(DnsResourceRecordTypeEnum.Cname, record.Data);

            return NormalizeDomain(data.Target.ToString());
        }
        catch (Exception exception)
            when (exception
                    is FormatException
                        or ArgumentException
                        or IndexOutOfRangeException
                        or NotSupportedException
            )
        {
            return null;
        }
    }

    /// <inheritdoc />
    public DnsMessage BuildDeniedResponse(DnsMessage request)
    {
        DnsFilterOptions settings = options.CurrentValue;
        return BuildPolicyResponse(request, settings, settings.BlockResponseMode);
    }

    private static DnsMessage BuildPolicyResponse(
        DnsMessage request,
        DnsFilterOptions settings,
        DnsFilterBlockResponseModeEnum mode
    )
    {
        DnsQuestion question = request.Questions.FirstOrDefault();
        DnsMessage response = new()
        {
            Id = request.Id,
            IsResponse = true,
            Opcode = request.Opcode,
            RecursionDesired = request.RecursionDesired,
            // This code cannot know whether recursion is available to this client, and echoing
            // RD would only repeat the client's request, so false is the value that never
            // misleads.
            RecursionAvailable = false,
            CheckingDisabled = request.CheckingDisabled,
            ResponseCode = mode switch
            {
                DnsFilterBlockResponseModeEnum.Refused => DnsResponseCodeEnum.Refused,
                DnsFilterBlockResponseModeEnum.SinkholeAddress
                or DnsFilterBlockResponseModeEnum.NoData => DnsResponseCodeEnum.NoError,
                _ => DnsResponseCodeEnum.NxDomain,
            },
            Questions = [.. request.Questions],
        };

        if (request.Edns is not null)
        {
            // RFC 8914 §4.16 identifies a local policy block. Extra text could disclose list names.
            response.Edns = new DnsEdnsOptions(
                0,
                DnsQueryDispatcher.DefaultUdpPayloadSizeOctets,
                request.Edns.DnssecOk,
                []
            ).WithExtendedError(ExtendedDnsErrorCodeEnum.Blocked);
        }

        if (question is null || mode == DnsFilterBlockResponseModeEnum.Refused)
            return response;

        uint ttl = settings.SinkholeTimeToLiveSeconds;
        if (
            mode == DnsFilterBlockResponseModeEnum.SinkholeAddress
            && question.Type is DnsResourceRecordTypeEnum.A or DnsResourceRecordTypeEnum.Aaaa
        )
        {
            IPAddress address = IPAddress.Parse(
                question.Type == DnsResourceRecordTypeEnum.A
                    ? settings.SinkholeAddressV4
                    : settings.SinkholeAddressV6
            );
            response.Answers.Add(
                new DnsResourceRecord(
                    question.Name,
                    question.Type,
                    DnsClassEnum.Internet,
                    ttl,
                    address.GetAddressBytes()
                )
            );
        }
        else
        {
            // RFC 2308 §5 limits negative caching to the smaller of the SOA TTL and MINIMUM.
            SoaRecordData soa = new(DnsName.Root, DnsName.Root, 0, 0, 0, 0, ttl);
            response.AuthorityRecords.Add(
                new DnsResourceRecord(
                    question.Name,
                    DnsResourceRecordTypeEnum.Soa,
                    question.Class,
                    ttl,
                    new SoaRecordDataCodec().Write(soa)
                )
            );
        }

        return response;
    }

    /// <summary>
    ///     This method returns the enabled lists of one kind that apply to a client: every list
    ///     assigned to each enabled non-default group whose networks contain the client address,
    ///     whose <see cref="DnsClientGroupNetworkEntity.ClientId" /> label matches
    ///     <paramref name="clientId" />, or that the resolved <see cref="DnsClientEntity" /> belongs
    ///     to. When no group matches, the default group's lists apply. The resolved client's direct
    ///     <see cref="DnsClientListAssignmentEntity" /> rows are always added, and so is every
    ///     list marked <see cref="DnsFilterListEntity.AppliesToAllClients" />.
    /// </summary>
    private async ValueTask<IReadOnlyList<DnsFilterList>> ResolveApplicableListsAsync(
        IPAddress remoteAddress,
        string clientId,
        DnsFilterListKindEnum kind,
        CancellationToken stoppingToken
    )
    {
        DnsFilterConfiguration configuration = await cache.GetConfigurationAsync(stoppingToken);

        List<DnsFilterGroup> matchedGroups = [];

        foreach (DnsFilterGroup group in configuration.MatchableGroups)
        {
            // A group matches by a Cidr row containing the source address, or by a ClientId row
            // matching the ClientID from a DoH path or TLS server name (see
            // DnsClientGroupNetworkEntity.ClientId).
            bool matchesNetwork =
                remoteAddress is not null
                && group.Networks.Any(network => network.Network?.Contains(remoteAddress) == true);
            bool matchesClientId =
                clientId is not null
                && group.Networks.Any(network => MatchesClientId(network.ClientId, clientId));

            if (matchesNetwork || matchesClientId)
                matchedGroups.Add(group);
        }

        // The client registry is a third way into a group, added to the matches above. A
        // disabled client contributes neither its group nor its direct list assignments.
        DnsClientInfo resolvedClient = await ResolveClientAsync(remoteAddress, stoppingToken);

        if (
            resolvedClient?.ClientGroupId is { } clientGroupId
            && configuration.EnabledGroups.TryGetValue(
                clientGroupId,
                out DnsFilterGroup clientGroup
            )
            && matchedGroups.All(group => group.Id != clientGroup.Id)
        )
            matchedGroups.Add(clientGroup);

        // The default group applies only when no group matched by any of the three means.
        if (matchedGroups.Count == 0 && configuration.DefaultGroup is { } defaultGroup)
            matchedGroups.Add(defaultGroup);

        HashSet<Guid> listIds = [];

        foreach (DnsFilterGroup group in matchedGroups)
            listIds.UnionWith(group.ListIds);

        // A list marked for every client applies to everyone, whether or not a group or client
        // matched, and no assignment can take it away.
        listIds.UnionWith(configuration.AllClientListIds);

        // The resolved client's direct list assignments apply whether or not it matched a group.
        if (
            resolvedClient is not null
            && configuration.ClientListIds.TryGetValue(resolvedClient.ClientId, out Guid[] direct)
        )
            listIds.UnionWith(direct);

        List<DnsFilterList> lists = [];

        foreach (Guid listId in listIds)
        {
            if (
                configuration.Lists.TryGetValue(listId, out DnsFilterList list)
                && list.Kind == kind
            )
                lists.Add(list);
        }

        return lists;
    }

    /// <summary>
    ///     This method resolves a query's source address to its registered, enabled client.
    ///     Returns <see langword="null" /> when the resolver or the client directory is missing,
    ///     the address has no mapping, no client is registered for it, or that client is disabled.
    /// </summary>
    private async ValueTask<DnsClientInfo> ResolveClientAsync(
        IPAddress remoteAddress,
        CancellationToken stoppingToken
    )
    {
        if (remoteAddress is null || clientIdentityResolver is null || clientDirectory is null)
            return null;

        ClientIdentityResolution resolution = await clientIdentityResolver.ResolveAsync(
            remoteAddress,
            stoppingToken
        );

        if (resolution is null)
            return null;

        DnsClientInfo client = await clientDirectory.FindAsync(
            resolution.ClientIdentifier,
            resolution.ProtocolVersion,
            stoppingToken
        );

        return client is { IsDisabled: false } ? client : null;
    }

    /// <summary>
    ///     This method checks one IP address against already-resolved network lists
    ///     (<see cref="DnsFilterListKindEnum.ClientSource" /> or <see cref="DnsFilterListKindEnum.ResponseIp" />).
    ///     Entries are matched with <see cref="NetworkEntry.Contains" />, which treats
    ///     an IPv4-mapped IPv6 address as its IPv4 form.
    /// </summary>
    private async Task<DnsFilterDecision> EvaluateNetworkListsAsync(
        IReadOnlyList<DnsFilterList> lists,
        IPAddress address,
        DnsFilterMatchKindEnum kind,
        CancellationToken stoppingToken
    )
    {
        DnsFilterList blockList = null;
        bool allowMatch = false;

        foreach (DnsFilterList list in lists)
        {
            DnsFilterListIndex entries = await cache.GetEntriesAsync(list, stoppingToken);

            if (!entries.ContainsAddress(address))
                continue;

            if (list.Action == DnsFilterListActionEnum.Block)
                blockList ??= list;
            else
                allowMatch = true;
        }

        return BlockWins(blockList, allowMatch)
            ? DnsFilterDecision.Denied(
                kind,
                blockList.Id,
                blockList.Name,
                address.ToString(),
                "a network filter list"
            )
            : DnsFilterDecision.Allowed;
    }

    /// <summary>
    ///     This method checks whether a <see cref="DnsClientGroupNetworkEntity.ClientId" />-kind
    ///     row's label matches a query's ClientID, case-insensitively.
    /// </summary>
    private static bool MatchesClientId(string entryClientId, string queryClientId) =>
        !string.IsNullOrWhiteSpace(entryClientId)
        && string.Equals(entryClientId, queryClientId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    ///     This method matches a wildcard or regex entry against the queried name with the regex
    ///     the index compiled for it. An entry whose pattern did not compile (the cache logs
    ///     that when it loads the list) or is blank counts as no match, and so does a match
    ///     timeout, which is logged; neither throws.
    /// </summary>
    private bool MatchesPatternEntry(string queriedPresentation, DnsFilterPatternEntry entry)
    {
        Regex regex = entry.MatchRegex;

        if (regex is null)
            return false;

        try
        {
            return regex.IsMatch(queriedPresentation);
        }
        catch (RegexMatchTimeoutException)
        {
            // Only a pattern on the backtracking fallback can time out. It must not stall or fail the query, so a timeout is no match.
            logger.LogWarning(
                "A {Kind} filter list entry pattern timed out matching a query name; treating as a non-match. "
                    + "Pattern: {Pattern}",
                entry.Kind,
                entry.Value
            );

            return false;
        }
    }

    /// <summary>
    ///     This method compiles a pattern case-insensitively and returns <see langword="null" />
    ///     instead of throwing when the pattern is malformed. It prefers the linear-time engine
    ///     (<see cref="CompileLinearOrNull" />) and otherwise returns the backtracking regex
    ///     (<see cref="CompileBacktrackingOrNull" />). A pattern is valid exactly when the
    ///     backtracking engine accepts it, so this choice never changes what
    ///     <c>FilterListEntriesController</c> and <c>FilterPatternPreviewController</c>, which
    ///     call this method to validate and preview patterns, accept.
    /// </summary>
    public static Regex CompileOrNull(string pattern) =>
        CompileLinearOrNull(pattern) ?? CompileBacktrackingOrNull(pattern);

    /// <summary>
    ///     This method compiles a pattern case-insensitively with
    ///     <see cref="RegexOptions.NonBacktracking" />, which matches in time linear in the name,
    ///     so a catastrophic pattern such as <c>^(a+)+$</c> neither stalls a query nor times out
    ///     and needs no timeout. It returns <see langword="null" /> for a malformed pattern and
    ///     for one that engine refuses (backreferences, lookarounds, atomic groups, conditionals);
    ///     those run on the regex of <see cref="CompileBacktrackingOrNull" /> instead. Building one
    ///     costs far more memory than a backtracking regex (the index builds it on first use, see
    ///     <see cref="DnsFilterLinearMatcher" />).
    /// </summary>
    public static Regex CompileLinearOrNull(string pattern)
    {
        try
        {
            return new Regex(
                pattern,
                RegexOptions.IgnoreCase
                    | RegexOptions.CultureInvariant
                    | RegexOptions.NonBacktracking
            );
        }
        catch (NotSupportedException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    ///     This method compiles a pattern case-insensitively on the backtracking engine with
    ///     <see cref="RegexMatchTimeout" />, and returns <see langword="null" /> when the pattern
    ///     is malformed. This engine decides whether a pattern is valid. It is also the engine a
    ///     pattern the linear one refuses runs on; a timeout there counts as no match (see
    ///     <see cref="MatchesPatternEntry" />) so a bad pattern cannot stall queries, at the price
    ///     that the name is not blocked (or, on an allow list, not allowed).
    /// </summary>
    public static Regex CompileBacktrackingOrNull(string pattern)
    {
        try
        {
            return new Regex(
                pattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                RegexMatchTimeout
            );
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    ///     This method turns a shell-style glob into an anchored regex pattern: <c>*</c> matches any
    ///     run of characters (dots included), <c>?</c> matches one character, and everything else
    ///     is escaped, so a wildcard author never needs regex syntax. Case is handled by
    ///     <see cref="CompileOrNull" />.
    /// </summary>
    public static string BuildWildcardRegexPattern(string glob)
    {
        string escaped = Regex.Escape(glob).Replace(@"\*", ".*").Replace(@"\?", ".");

        return "^" + escaped + "$";
    }

    /// <summary>
    ///     This method normalizes a domain to lowercase with no trailing dot, so
    ///     <see cref="DnsName.ToString" />'s always-fully-qualified form compares correctly
    ///     against an operator-entered value that may or may not have one.
    /// </summary>
    private static string NormalizeDomain(string value) =>
        DnsFilterListIndex.NormalizeDomain(value);
}
