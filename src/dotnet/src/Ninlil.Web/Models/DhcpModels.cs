using System.Text.Json.Serialization;
using Ninlil.Dhcp.Common.Enum;
using Ninlil.Dhcp.Data.Abstractions.Enum;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     This class carries the fields used to create or fully replace a DHCP scope
///     (<c>POST /api/dhcp-scopes</c>, <c>PUT /api/dhcp-scopes/{id}</c>).
/// </summary>
/// <param name="Name">An operator-chosen, human-readable, unique name for the scope.</param>
/// <param name="ProtocolVersion">Whether this is a DHCPv4 or a DHCPv6 scope.</param>
/// <param name="Kind">
///     What the scope hands out: addresses, or (DHCPv6 only) RFC 9915 delegated prefixes.
///     Defaults to <c>AddressAssignment</c>, the only valid value for a
///     DHCPv4 scope.
/// </param>
/// <param name="RangeStartAddress">The first address of the pool the scope leases from, inclusive.</param>
/// <param name="RangeEndAddress">The last address of the pool the scope leases from, inclusive.</param>
/// <param name="SubnetPrefixLength">The prefix length, in bits, of the network the range belongs to.</param>
/// <param name="DefaultLeaseDuration">The lease duration granted to a client that does not ask for one.</param>
/// <param name="MaxLeaseDuration">The longest lease duration the scope grants.</param>
/// <param name="IsDisabled">Whether the scope is disabled.</param>
/// <param name="GatewayAddresses">The router (default gateway) addresses the scope hands out, in order of preference. They must be IPv4 addresses, and the list must be empty on a DHCPv6 scope, because DHCPv6 has no router option (Router Advertisements supply routers).</param>
/// <param name="DnsServerAddresses">The DNS server addresses the scope hands out, in order of preference. They must be of the scope's protocol (IPv4 on a DHCPv4 scope, IPv6 on a DHCPv6 scope).</param>
/// <param name="Comments">Free-form operator notes about the scope.</param>
/// <param name="DnsZoneId">
///     The DNS zone in which a lease from this scope registers an A or AAAA record for the
///     client's host name, or <see langword="null" /> to turn off DHCP-to-DNS registration for
///     the scope.
/// </param>
/// <param name="BootFileName">
///     The boot file a PXE client leasing from this scope should request, or
///     <see langword="null" /> to offer none.
/// </param>
/// <param name="NextServerAddress">
///     The TFTP (or other boot) server a PXE client should contact for
///     <c>bootFileName</c>, or <see langword="null" /> to use this server's Server
///     Identifier address.
/// </param>
/// <param name="DelegatedPrefixLength">
///     The length, in bits, of each prefix the scope delegates. Required when
///     <c>kind</c> is <c>PrefixDelegation</c>, and must be
///     <see langword="null" /> otherwise.
/// </param>
public record DhcpScopeWriteRequest(
    string Name,
    InternetProtocolVersionEnum ProtocolVersion,
    string RangeStartAddress,
    string RangeEndAddress,
    int SubnetPrefixLength,
    TimeSpan DefaultLeaseDuration,
    TimeSpan MaxLeaseDuration,
    bool IsDisabled = false,
    List<string> GatewayAddresses = null,
    List<string> DnsServerAddresses = null,
    string Comments = null,
    Guid? DnsZoneId = null,
    string BootFileName = null,
    string NextServerAddress = null,
    DhcpScopeKindEnum Kind = DhcpScopeKindEnum.AddressAssignment,
    int? DelegatedPrefixLength = null
)
{
    /// <summary>Single addresses and inclusive start-end ranges skipped by dynamic allocation.</summary>
    public List<string> ExcludedRanges { get; init; }

    /// <summary>Whether admission requires a scope reservation or a known device in the client registry.</summary>
    public bool KnownClientsOnly { get; init; }

    /// <summary>
    ///     How DNS registration handles a host name held by a static record or another active
    ///     lease. The default <c>Refuse</c> logs a warning. <c>AppendSuffix</c> tries a stable
    ///     per-client suffix once. This setting takes effect only when a DNS zone is assigned.
    /// </summary>
    public DhcpHostNameConflictPolicyEnum HostNameConflictPolicy { get; init; } =
        DhcpHostNameConflictPolicyEnum.Refuse;
}

/// <summary>
///     This class carries a DHCP scope, as returned by the list, get and write endpoints of
///     <c>/api/dhcp-scopes</c>. The fields mean what they mean in
///     <see cref="DhcpScopeWriteRequest" />.
/// </summary>
public record DhcpScopeDetail(
    Guid Id,
    string Name,
    InternetProtocolVersionEnum ProtocolVersion,
    string RangeStartAddress,
    string RangeEndAddress,
    int SubnetPrefixLength,
    TimeSpan DefaultLeaseDuration,
    TimeSpan MaxLeaseDuration,
    bool IsDisabled,
    IReadOnlyList<string> GatewayAddresses,
    IReadOnlyList<string> DnsServerAddresses,
    string Comments,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    Guid? DnsZoneId,
    string BootFileName,
    string NextServerAddress,
    DhcpScopeKindEnum Kind,
    int? DelegatedPrefixLength
)
{
    /// <summary>Single addresses and inclusive start-end ranges skipped by dynamic allocation.</summary>
    public IReadOnlyList<string> ExcludedRanges { get; init; } = [];

    /// <summary>Whether admission requires a scope reservation or a known device in the client registry.</summary>
    public bool KnownClientsOnly { get; init; }

    /// <summary>
    ///     How DNS registration handles a host name held by a static record or another active
    ///     lease. The default <c>Refuse</c> logs a warning. <c>AppendSuffix</c> tries a stable
    ///     per-client suffix once. This setting takes effect only when a DNS zone is assigned.
    /// </summary>
    public DhcpHostNameConflictPolicyEnum HostNameConflictPolicy { get; init; } =
        DhcpHostNameConflictPolicyEnum.Refuse;
}

/// <summary>
///     This record is the REST shape of one scope's utilization
///     (<c>GET /api/dhcp-scopes/{id}/statistics</c>). The figures are computed on each request, not
///     cached. <c>totalSlots</c> and <c>availableSlots</c> are decimal strings rather than JSON
///     numbers because an IPv6 range can hold far more addresses than a JSON number represents
///     exactly (a <c>/64</c> holds 2^64).
/// </summary>
/// <param name="ScopeId">The identifier of the scope the figures describe.</param>
/// <param name="ScopeName">The name of the scope the figures describe.</param>
/// <param name="ProtocolVersion">Whether this is a DHCPv4 or a DHCPv6 scope.</param>
/// <param name="Kind">What the scope hands out.</param>
/// <param name="TotalSlots">
///     How many non-excluded slots the scope's range holds, as a decimal string. A slot is an address for an
///     <c>AddressAssignment</c> scope, or a block-aligned delegable
///     prefix for a <c>PrefixDelegation</c> scope.
/// </param>
/// <param name="LeasedCount">How many slots are actively leased.</param>
/// <param name="OfferedCount">How many slots are offered and awaiting the client's request.</param>
/// <param name="ReservedCount">How many enabled static reservations the scope has.</param>
/// <param name="AvailableSlots">
///     <c>totalSlots</c> minus every distinct non-excluded slot held by a blocking lease or an
///     enabled reservation, as a decimal string; never negative.
/// </param>
public record DhcpScopeStatisticsDetail(
    Guid ScopeId,
    string ScopeName,
    InternetProtocolVersionEnum ProtocolVersion,
    DhcpScopeKindEnum Kind,
    string TotalSlots,
    int LeasedCount,
    int OfferedCount,
    int ReservedCount,
    string AvailableSlots
);

/// <summary>
///     This class carries the fields used to create or fully replace a static reservation
///     in a DHCP scope (<c>POST</c> and <c>PUT</c> under <c>/api/dhcp-scopes/{scopeId}/reservations</c>).
/// </summary>
/// <param name="ClientIdentifier">The client's identifier: a MAC address for DHCPv4, or a DUID for DHCPv6, in hex. Accepted spellings are <c>aa:bb:cc:dd:ee:ff</c>, <c>aa-bb-cc-dd-ee-ff</c>, <c>aabb.ccdd.eeff</c> and <c>aabbccddeeff</c> (up to 85 bytes); it is stored and returned as <c>aa:bb:cc:dd:ee:ff</c>.</param>
/// <param name="IpAddress">The fixed IP address reserved for the client; it is stored and returned in canonical form (for example <c>2001:db8::10</c>).</param>
/// <param name="HostName">An operator-supplied host name for the reservation, or <see langword="null" /> for none.</param>
/// <param name="IsDisabled">Whether the reservation is disabled.</param>
/// <param name="Comments">Free-form operator notes about the reservation.</param>
public record DhcpReservationWriteRequest(
    string ClientIdentifier,
    string IpAddress,
    string HostName = null,
    bool IsDisabled = false,
    string Comments = null
);

/// <summary>
///     This class carries a DHCP reservation, as returned by the list, get and write endpoints
///     under <c>/api/dhcp-scopes/{scopeId}/reservations</c>.
/// </summary>
public record DhcpReservationDetail(
    Guid Id,
    Guid ScopeId,
    string ClientIdentifier,
    string IpAddress,
    string HostName,
    bool IsDisabled,
    string Comments,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc
);

/// <summary>
///     This class carries the fields used to create or fully replace a custom, raw DHCP option
///     in a scope (<c>POST</c> and <c>PUT</c> under <c>/api/dhcp-scopes/{scopeId}/custom-options</c>).
///     A DHCPv4 scope sends it as an option with that tag and a DHCPv6 scope as an option with
///     that code, in every reply that carries configuration.
/// </summary>
/// <param name="OptionTag">
///     The option's numeric tag (on a DHCPv6 scope, its option code). On a DHCPv6 scope use 1 to
///     255 except the codes the server writes itself (1, 2, 3, 4, 5, 6, 8, 9, 11, 13, 14, 18, 19,
///     20, 25, 26, 37 and 39), with a value of at most 65 535 bytes; code 24 (Domain Search List)
///     must be domain names in uncompressed wire form (RFC 3646 Section 4, which points to RFC 9915 Section 10). On a DHCPv4 scope use 1 to 254, except 52 (Option Overload), 53 (DHCP Message Type)
///     and 82 (Relay Agent Information), which the server or relay agent sets itself. 0 (Pad) and
///     255 (End) are reserved markers. The value is at most 255 bytes. Tags 66 (TFTP Server Name)
///     and 67 (Bootfile Name) are text and must be printable ASCII; a binary address belongs in
///     tag 150.
/// </param>
/// <param name="ValueHex">
///     The option's raw value bytes as a hexadecimal string with an even number of digits; it is
///     stored in uppercase. It is not used, and may be blank, when
///     <c>valueSource</c> is <c>ServerAddress</c>.
/// </param>
/// <param name="IsDisabled">Whether the custom option is disabled.</param>
/// <param name="ValueSource">
///     Where the delivered value comes from (see <see cref="DhcpOptionValueSourceEnum" />).
///     Defaults to <c>Custom</c>, which sends
///     <c>valueHex</c>.
/// </param>
/// <param name="Comments">Free-form operator notes about the custom option.</param>
public record DhcpScopeCustomOptionWriteRequest(
    byte OptionTag,
    string ValueHex,
    bool IsDisabled = false,
    DhcpOptionValueSourceEnum ValueSource = DhcpOptionValueSourceEnum.Custom,
    string Comments = null
);

/// <summary>
///     This class carries a scope's custom option, as returned by the list, get and write
///     endpoints under <c>/api/dhcp-scopes/{scopeId}/custom-options</c>.
/// </summary>
public record DhcpScopeCustomOptionDetail(
    Guid Id,
    Guid ScopeId,
    byte OptionTag,
    string ValueHex,
    bool IsDisabled,
    DhcpOptionValueSourceEnum ValueSource,
    string Comments,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc
);

/// <summary>
///     This class carries the fields used to create or fully replace a tag-based conditional
///     option delivery rule (<c>POST /api/dhcp-tag-rules</c>, <c>PUT /api/dhcp-tag-rules/{id}</c>).
///     Matching rules apply in ascending priority, then creation time, and each rule's options
///     replace earlier values for the same tag, so the last rule applied wins. Every match field is
///     optional; the set ones must all match.
/// </summary>
/// <param name="Name">An operator-chosen, descriptive name for the rule.</param>
/// <param name="ScopeId">
///     The one scope the rule applies to, or <see langword="null" /> for a DHCPv4 rule that applies
///     to clients of every DHCPv4 scope. A DHCPv6 rule must name a DHCPv6 scope; there is no rule
///     for every DHCPv6 scope.
/// </param>
/// <param name="Priority">The rule's evaluation order, ascending; a later rule's option overrides an earlier one's. Defaults to 0.</param>
/// <param name="IsDisabled">Whether the rule is disabled.</param>
/// <param name="VendorClassIdentifierMatch">The Vendor Class Identifier value the rule matches, or <see langword="null" />.</param>
/// <param name="VendorClassIdentifierMatchMode">How <c>vendorClassIdentifierMatch</c> is compared.</param>
/// <param name="UserClassMatch">The User Class value the rule matches, or <see langword="null" />.</param>
/// <param name="UserClassMatchMode">How <c>userClassMatch</c> is compared.</param>
/// <param name="RelayAgentCircuitIdHex">The Agent Circuit ID the rule requires, as hex, or <see langword="null" /> (DHCPv4 rules only; a DHCPv6-scope rule with it is refused).</param>
/// <param name="RelayAgentRemoteIdHex">The relay agent (DHCPv4) or DHCPv6 Remote ID the rule requires, as hex, or <see langword="null" />.</param>
/// <param name="RelayInterfaceIdHex">The DHCPv6 Interface-ID the rule requires, as hex, or <see langword="null" /> (DHCPv6-scope rules only; a global or DHCPv4-scope rule with it is refused).</param>
/// <param name="VendorClassEnterpriseNumber">The IANA Enterprise Number a DHCPv6 Vendor Class option must carry, or <see langword="null" /> (DHCPv6-scope rules only; a global or DHCPv4-scope rule with it is refused).</param>
/// <param name="Comments">Free-form operator notes about the rule.</param>
public record DhcpTagRuleWriteRequest(
    string Name,
    Guid? ScopeId,
    int Priority = 0,
    bool IsDisabled = false,
    string VendorClassIdentifierMatch = null,
    Dhcpv4TagMatchModeEnum VendorClassIdentifierMatchMode = Dhcpv4TagMatchModeEnum.Exact,
    string UserClassMatch = null,
    Dhcpv4TagMatchModeEnum UserClassMatchMode = Dhcpv4TagMatchModeEnum.Exact,
    string RelayAgentCircuitIdHex = null,
    string RelayAgentRemoteIdHex = null,
    string RelayInterfaceIdHex = null,
    uint? VendorClassEnterpriseNumber = null,
    string Comments = null
);

/// <summary>
///     This class carries a tag rule, as returned by the list, get and write endpoints of
///     <c>/api/dhcp-tag-rules</c>.
/// </summary>
public record DhcpTagRuleDetail(
    Guid Id,
    string Name,
    Guid? ScopeId,
    int Priority,
    bool IsDisabled,
    string VendorClassIdentifierMatch,
    Dhcpv4TagMatchModeEnum VendorClassIdentifierMatchMode,
    string UserClassMatch,
    Dhcpv4TagMatchModeEnum UserClassMatchMode,
    string RelayAgentCircuitIdHex,
    string RelayAgentRemoteIdHex,
    string RelayInterfaceIdHex,
    uint? VendorClassEnterpriseNumber,
    string Comments,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc
);

/// <summary>
///     This class carries the fields used to create or fully replace an option a tag rule
///     contributes (<c>POST</c> and <c>PUT</c> under <c>/api/dhcp-tag-rules/{tagRuleId}/options</c>).
/// </summary>
/// <param name="OptionTag">
///     The option's numeric tag, as in <c>DhcpScopeCustomOptionWriteRequest.optionTag</c>.
///     Those limits apply to a global rule and to a rule for a DHCPv4 scope. A rule for a DHCPv6
///     scope rejects tag 0, values over 65 535 bytes and the option codes the server writes
///     itself (1, 2, 3, 4, 5, 6, 8, 9, 11, 13, 14, 18, 19, 20, 25, 26, 37 and 39). Its code 24
///     (Domain Search List) must be domain names in uncompressed wire form (RFC 3646 Section 4, which
///     points to RFC 9915 Section 10).
/// </param>
/// <param name="ValueHex">
///     The option's raw value bytes as hexadecimal, as in
///     <c>DhcpScopeCustomOptionWriteRequest.valueHex</c>. It is not used, and may be
///     blank, when <c>valueSource</c> is
///     <c>ServerAddress</c>.
/// </param>
/// <param name="ValueSource">
///     Where the delivered value comes from, as in
///     <c>DhcpScopeCustomOptionWriteRequest.valueSource</c>.
/// </param>
public record DhcpTagRuleOptionWriteRequest(
    byte OptionTag,
    string ValueHex,
    DhcpOptionValueSourceEnum ValueSource = DhcpOptionValueSourceEnum.Custom
);

/// <summary>
///     This class carries one option of a tag rule, as returned by the list, get and write
///     endpoints under <c>/api/dhcp-tag-rules/{tagRuleId}/options</c>.
/// </summary>
public record DhcpTagRuleOptionDetail(
    Guid Id,
    Guid TagRuleId,
    byte OptionTag,
    string ValueHex,
    DhcpOptionValueSourceEnum ValueSource,
    DateTimeOffset CreatedAtUtc
);

/// <summary>
///     This class carries one DHCP lease, as returned by the list and get endpoints of
///     <c>/api/dhcp-leases</c>. There is no write request: the allocation engine creates and
///     updates leases as clients come and go, and an operator can only release one
///     (<c>POST /api/dhcp-leases/{id}/release</c>). <c>prefixLength</c> is set only for a
///     DHCPv6 Prefix Delegation lease and is <see langword="null" /> for an address lease.
///     <para>
///         <b>Declined addresses.</b> When a client declines an address (RFC 2131 Section 4.3.3),
///         the lease row becomes a quarantine row: <c>clientIdentifier</c> is
///         <c>declined:&lt;address&gt;</c> (for example <c>declined:192.0.2.55</c>), <c>state</c>
///         is <c>Expired</c> and <c>leaseExpiresAtUtc</c> is the end of the quarantine, which is
///         <c>declinedAddressQuarantineDuration</c> after the decline (see
///         <see cref="DhcpCoreSettingsDetail" />). No client owns the row, and the address is not
///         offered to any client until that time. <c>POST /api/dhcp-leases/{id}/release</c> on a
///         quarantine row sets <c>state</c> to <c>Released</c> and ends the quarantine at once.
///     </para>
/// </summary>
public record DhcpLeaseDetail(
    Guid Id,
    InternetProtocolVersionEnum ProtocolVersion,
    string ScopeName,
    string ClientIdentifier,
    string IpAddress,
    string HostName,
    LeaseStateEnum State,
    DateTimeOffset? LeaseObtainedAtUtc,
    DateTimeOffset? LeaseExpiresAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    int? PrefixLength
);

/// <summary>
///     This record is the REST shape of part of configuration section <c>DhcpServer:Core</c>,
///     the settings shared by the local DHCP engines (<c>GET /api/dhcp-settings/core</c>).
/// </summary>
/// <param name="ServerIdentifierAddress">
///     The IPv4 address the server identifies itself as, or <see langword="null" /> to detect it
///     at startup.
/// </param>
/// <param name="OfferHoldDuration">How long an offered address is held for the client before it is reclaimed. Defaults to 30 seconds.</param>
/// <param name="DeclinedAddressQuarantineDuration">How long an address a client declined is kept out of use. Defaults to 10 minutes.</param>
/// <param name="LeaseExpirySweepInterval">
///     How often the server looks for leases that have expired. Defaults to one minute. This is the
///     one core setting that applies without a restart: the value shown is the one in effect now.
/// </param>
public record DhcpCoreSettingsDetail(
    string ServerIdentifierAddress,
    TimeSpan OfferHoldDuration,
    TimeSpan DeclinedAddressQuarantineDuration,
    TimeSpan LeaseExpirySweepInterval
)
{
    /// <summary>
    ///     Whether DHCPv4 checks fresh addresses for conflicts before offering them. Defaults to
    ///     <see langword="true" />. The value shown is the one loaded at startup.
    /// </summary>
    public bool EnableAddressConflictDetection { get; init; } = true;

    /// <summary>
    ///     How long DHCPv4 waits for each conflict probe. Defaults to 500 milliseconds.
    ///     The value shown is the one loaded at startup.
    /// </summary>
    public TimeSpan AddressConflictProbeTimeout { get; init; } = TimeSpan.FromMilliseconds(500);
}

/// <summary>
///     This record is the REST shape of the DHCPv4 UDP listener's settings
///     (<c>GET /api/dhcp-settings/protocol</c>).
/// </summary>
/// <param name="Enable">Whether the listener starts at boot and answers DHCPv4 traffic. Defaults to <see langword="false" />.</param>
/// <param name="ServerPort">The port the listener binds to. Defaults to 67.</param>
/// <param name="ClientPort">The port a reply sent directly to a client goes to. Defaults to 68.</param>
public record DhcpProtocolSettingsDetail(bool Enable, int ServerPort, int ClientPort);

/// <summary>
///     This record is the REST shape of the DHCPv4 relay settings
///     (<c>GET /api/dhcp-settings/relay</c>): whether the server relays DHCPv4 requests to upstream
///     servers instead of answering them from its own scopes.
/// </summary>
/// <param name="Enable">Whether the server acts as a DHCPv4 relay agent. Defaults to <see langword="false" />.</param>
/// <param name="UpstreamServerAddresses">The IPv4 addresses of the upstream DHCPv4 servers requests are forwarded to.</param>
/// <param name="UpstreamServerPort">The UDP port the upstream servers listen on. Defaults to 67.</param>
/// <param name="RelayAgentAddress">
///     The IPv4 address the relay puts in <c>giaddr</c>, or <see langword="null" /> to detect it
///     at startup.
/// </param>
/// <param name="RelayAgentCircuitId">The Agent Circuit ID text added to each client request the relay receives directly (one whose <c>giaddr</c> is zero), or <see langword="null" /> for none. Printable ASCII, at most 253 characters, and at most 251 together with the Remote ID.</param>
/// <param name="RelayAgentRemoteId">The Agent Remote ID text added to each client request the relay receives directly (one whose <c>giaddr</c> is zero), or <see langword="null" /> for none. Printable ASCII, at most 253 characters, and at most 251 together with the Circuit ID.</param>
public record DhcpRelaySettingsDetail(
    bool Enable,
    IReadOnlyList<string> UpstreamServerAddresses,
    int UpstreamServerPort,
    string RelayAgentAddress,
    string RelayAgentCircuitId,
    string RelayAgentRemoteId
);

/// <summary>
///     This record is the REST shape of the DHCPv6 UDP listener's settings
///     (<c>GET /api/dhcp-settings/dhcpv6-protocol</c>); the DHCPv6 counterpart of
///     <see cref="DhcpProtocolSettingsDetail" />.
/// </summary>
/// <param name="Enable">Whether the listener starts at boot and answers DHCPv6 traffic. Defaults to <see langword="false" />.</param>
/// <param name="ServerPort">The port the listener binds to. Defaults to 547, the IANA DHCPv6 server port.</param>
/// <param name="ClientPort">The port a reply is unicast to. Defaults to 546, the IANA DHCPv6 client port.</param>
public record Dhcpv6ProtocolSettingsDetail(bool Enable, int ServerPort, int ClientPort);

/// <summary>
///     This record is the REST shape of the DHCPv6 relay settings
///     (<c>GET /api/dhcp-settings/dhcpv6-relay</c>): whether the server acts as an RFC 9915 DHCPv6
///     relay agent instead of answering from its own scopes. It is the DHCPv6 counterpart of
///     <see cref="DhcpRelaySettingsDetail" />.
/// </summary>
/// <param name="Enable">Whether the server acts as a DHCPv6 relay agent. Defaults to <see langword="false" />.</param>
/// <param name="UpstreamServerAddresses">The IPv6 addresses of the upstream DHCPv6 servers RELAY-FORW messages are sent to.</param>
/// <param name="UpstreamServerPort">The UDP port the upstream servers listen on. Defaults to 547.</param>
/// <param name="RelayLinkAddress">
///     The IPv6 address the relay puts in the RELAY-FORW "link-address" field, or
///     <see langword="null" /> to detect it at startup.
/// </param>
/// <param name="InterfaceId">The RFC 9915 Section 21.18 Interface-ID text added to every RELAY-FORW, or <see langword="null" /> for none.</param>
public record Dhcpv6RelaySettingsDetail(
    bool Enable,
    IReadOnlyList<string> UpstreamServerAddresses,
    int UpstreamServerPort,
    string RelayLinkAddress,
    string InterfaceId
);

/// <summary>
///     This record is the REST shape of configuration section <c>DhcpServer:Tftp</c>, the
///     bundled read-only RFC 1350 TFTP server (<c>GET /api/dhcp-settings/tftp</c>).
/// </summary>
/// <param name="Enable">Whether the TFTP server starts at boot. Defaults to <see langword="false" />.</param>
/// <param name="Port">The UDP port the TFTP server listens on. Defaults to 69.</param>
/// <param name="RootDirectory">The directory files are served from. Empty by default.</param>
/// <param name="RetransmitTimeoutSeconds">How long, in seconds, to wait for an acknowledgment before sending a block again. Defaults to 2.</param>
/// <param name="MaxRetransmissions">How many times one block is sent again before the transfer is abandoned. Defaults to 5.</param>
/// <param name="MaxConcurrentTransfers">How many transfers may run at once, at most 4 per client address. A request over the limit is dropped without a reply. At least 1. Defaults to 50.</param>
public record DhcpTftpSettingsDetail(
    bool Enable,
    int Port,
    string RootDirectory,
    double RetransmitTimeoutSeconds,
    int MaxRetransmissions,
    int MaxConcurrentTransfers
);

/// <summary>
///     This record is the REST shape of configuration section <c>DhcpServer:Protocol:Ra</c>
///     (<c>GET /api/dhcp-settings/ra-protocol</c>): whether the Router Advertisement listener runs
///     and how often it sends unsolicited advertisements. What an advertisement contains is in
///     <see cref="DhcpRaSettingsDetail" />, following the same split in the configuration.
/// </summary>
/// <param name="Enable">Whether the listener starts at boot, sending and answering Router Advertisement traffic. Defaults to <see langword="false" />.</param>
/// <param name="MinRouterAdvertisementInterval">The shortest interval between two unsolicited advertisements on one interface. Defaults to 198 seconds.</param>
/// <param name="MaxRouterAdvertisementInterval">The longest interval between two unsolicited advertisements on one interface. Defaults to 600 seconds.</param>
public record DhcpRaProtocolSettingsDetail(
    bool Enable,
    TimeSpan MinRouterAdvertisementInterval,
    TimeSpan MaxRouterAdvertisementInterval
);

/// <summary>
///     This record is the REST shape of configuration section <c>DhcpServer:Ra</c>
///     (<c>GET /api/dhcp-settings/ra</c>): what the server's Router Advertisements contain. The
///     transport and timing settings are in <see cref="DhcpRaProtocolSettingsDetail" />.
///     Each array in a PATCH replaces that list. The next advertisement uses the new values.
///     Only the top-level prefix list syncs to cluster peers. Overrides belong to one node.
/// </summary>
/// <param name="ManagedAddressConfiguration">The RFC 4861 "M" flag: hosts should get addresses from stateful DHCPv6. Defaults to <see langword="false" />.</param>
/// <param name="OtherConfiguration">The RFC 4861 "O" flag: hosts should use DHCPv6 for configuration other than addresses. Defaults to <see langword="false" />.</param>
/// <param name="RouterLifetime">How long a host may use this server as a default router; zero (the default) means not at all.</param>
/// <param name="CurrentHopLimit">The hop limit recommended for outgoing unicast packets; zero means no recommendation. Defaults to 64.</param>
/// <param name="ReachableTime">How long a neighbor is assumed reachable after confirmation; zero (the default) means no recommendation.</param>
/// <param name="RetransTimer">How long a host waits before sending a Neighbor Solicitation again; zero (the default) means no recommendation.</param>
/// <param name="LinkMtu">The link MTU to advertise, or <see langword="null" /> (the default) to send no MTU option.</param>
/// <param name="RecursiveDnsServers">The Recursive DNS Server addresses (RFC 8106 Section 5.1) advertised to SLAAC hosts.</param>
/// <param name="RecursiveDnsServerLifetime">How long a host may use <c>recursiveDnsServers</c>. Defaults to 1800 seconds.</param>
/// <param name="DnsSearchListDomains">The DNS Search List domains (RFC 8106 Section 5.2) advertised to SLAAC hosts.</param>
/// <param name="DnsSearchListLifetime">How long a host may use <c>dnsSearchListDomains</c>. Defaults to 1800 seconds.</param>
/// <param name="Routes">The specific routes advertised in RFC 4191 Section 2.3 Route Information options.</param>
/// <param name="Prefixes">Shared IPv6 networks advertised on interfaces that inherit the list.</param>
/// <param name="InterfaceOverrides">Node-local overrides for individual network interfaces.</param>
public record DhcpRaSettingsDetail(
    bool ManagedAddressConfiguration,
    bool OtherConfiguration,
    TimeSpan RouterLifetime,
    int CurrentHopLimit,
    TimeSpan ReachableTime,
    TimeSpan RetransTimer,
    uint? LinkMtu,
    IReadOnlyList<string> RecursiveDnsServers,
    TimeSpan RecursiveDnsServerLifetime,
    IReadOnlyList<string> DnsSearchListDomains,
    TimeSpan DnsSearchListLifetime,
    IReadOnlyList<DhcpRaRouteDetail> Routes,
    IReadOnlyList<DhcpRaInterfaceOverrideDetail> InterfaceOverrides,
    IReadOnlyList<DhcpRaPrefixDetail> Prefixes
);

/// <summary>
///     One IPv6 network advertised in a Prefix Information option (RFC 4861 §4.6.2).
///     Shared and interface-specific lists use the same fields and validation.
/// </summary>
/// <param name="Prefix">IPv6 network address without a slash or host bits. Multicast and link-local addresses are invalid.</param>
/// <param name="PrefixLength">Number of network bits from 0 to 128. Defaults to 64.</param>
/// <param name="OnLink">Whether hosts can reach the prefix directly. Defaults to true.</param>
/// <param name="Autonomous">Whether hosts can use SLAAC. Defaults to true and requires a /64.</param>
/// <param name="ValidLifetime">How long addresses stay valid after each advertisement. Defaults to 30 days.</param>
/// <param name="PreferredLifetime">How long addresses stay preferred, at most the valid lifetime. Defaults to 7 days.</param>
public record DhcpRaPrefixDetail(
    string Prefix,
    int PrefixLength,
    bool OnLink,
    bool Autonomous,
    TimeSpan ValidLifetime,
    TimeSpan PreferredLifetime
);

/// <summary>
///     This record is the REST shape of one entry of <c>DhcpServer:Ra:Routes</c>: a route
///     advertised in an RFC 4191 Section 2.3 Route Information option. It appears in
///     <c>DhcpRaSettingsDetail.routes</c> and in the <c>routes</c> array of
///     <c>PATCH /api/dhcp-settings/ra</c>.
/// </summary>
/// <param name="Prefix">The route's prefix, or <see langword="null" /> or empty when <c>prefixLength</c> is <c>0</c> (an entry that only sets the default route's preference).</param>
/// <param name="PrefixLength">The number of significant leading bits of <c>prefix</c>, 0 to 128. Defaults to 64.</param>
/// <param name="Preference">The route's preference (RFC 4191 Section 2.1) relative to other routes and default routers on the link. Defaults to Medium.</param>
/// <param name="RouteLifetime">How long the route stays valid, counted from each advertisement that carries it. Defaults to 1800 seconds.</param>
public record DhcpRaRouteDetail(
    string Prefix,
    int PrefixLength,
    RaRoutePreferenceEnum Preference,
    TimeSpan RouteLifetime
);

/// <summary>
///     This record is the REST shape of one entry of <c>DhcpServer:Ra:InterfaceOverrides</c>:
///     different Router Advertisement content for one network interface. It appears in
///     <c>DhcpRaSettingsDetail.interfaceOverrides</c> and in the <c>interfaceOverrides</c>
///     array of <c>PATCH /api/dhcp-settings/ra</c>. A <see langword="null" /> scalar field inherits
///     the matching global field. A <see langword="null" /> <c>recursiveDnsServers</c> or
///     <c>dnsSearchListDomains</c> inherits the global list; any other value, even an empty
///     list, replaces it.
///     The override's route list is configured in the JSON file. Saving the same interface
///     preserves those routes.
/// </summary>
/// <param name="InterfaceName">The OS-reported network interface name this override applies to (for example <c>eth0</c>), matched case-insensitively.</param>
/// <param name="Exclude">When <see langword="true" />, no Router Advertisements are sent on this interface and every other field is ignored.</param>
/// <param name="ManagedAddressConfiguration">Overrides <c>DhcpRaSettingsDetail.managedAddressConfiguration</c> for this interface, or inherits it when <see langword="null" />.</param>
/// <param name="OtherConfiguration">Overrides <c>DhcpRaSettingsDetail.otherConfiguration</c> for this interface, or inherits it when <see langword="null" />.</param>
/// <param name="RouterLifetime">Overrides <c>DhcpRaSettingsDetail.routerLifetime</c> for this interface, or inherits it when <see langword="null" />.</param>
/// <param name="CurrentHopLimit">Overrides <c>DhcpRaSettingsDetail.currentHopLimit</c> for this interface, or inherits it when <see langword="null" />.</param>
/// <param name="ReachableTime">Overrides <c>DhcpRaSettingsDetail.reachableTime</c> for this interface, or inherits it when <see langword="null" />.</param>
/// <param name="RetransTimer">Overrides <c>DhcpRaSettingsDetail.retransTimer</c> for this interface, or inherits it when <see langword="null" />.</param>
/// <param name="LinkMtu">Overrides <c>DhcpRaSettingsDetail.linkMtu</c> for this interface, or inherits it when <see langword="null" />.</param>
/// <param name="RecursiveDnsServers">Wholesale-replaces <c>DhcpRaSettingsDetail.recursiveDnsServers</c> for this interface when non-<see langword="null" />, or inherits the global list when <see langword="null" />.</param>
/// <param name="RecursiveDnsServerLifetime">Overrides <c>DhcpRaSettingsDetail.recursiveDnsServerLifetime</c> for this interface, or inherits it when <see langword="null" />.</param>
/// <param name="DnsSearchListDomains">Wholesale-replaces <c>DhcpRaSettingsDetail.dnsSearchListDomains</c> for this interface when non-<see langword="null" />, or inherits the global list when <see langword="null" />.</param>
/// <param name="DnsSearchListLifetime">Overrides <c>DhcpRaSettingsDetail.dnsSearchListLifetime</c> for this interface, or inherits it when <see langword="null" />.</param>
/// <param name="Prefixes">The interface's prefix list. Null inherits shared prefixes. An empty list advertises none.</param>
public record DhcpRaInterfaceOverrideDetail(
    string InterfaceName,
    bool Exclude,
    bool? ManagedAddressConfiguration,
    bool? OtherConfiguration,
    TimeSpan? RouterLifetime,
    int? CurrentHopLimit,
    TimeSpan? ReachableTime,
    TimeSpan? RetransTimer,
    uint? LinkMtu,
    IReadOnlyList<string> RecursiveDnsServers,
    TimeSpan? RecursiveDnsServerLifetime,
    IReadOnlyList<string> DnsSearchListDomains,
    TimeSpan? DnsSearchListLifetime,
    IReadOnlyList<DhcpRaPrefixDetail> Prefixes
);

/// <summary>
///     This enumeration names the four DHCP-family services that
///     <c>/api/dhcp-services</c> reports on and controls, one per service. The
///     <c>{kind}</c> route segment of <c>POST /api/dhcp-services/{kind}/start</c>
///     and <c>POST /api/dhcp-services/{kind}/stop</c> binds to it
///     by declared name only, case-insensitively, so a digit string or an unknown segment fails
///     model binding with 400 before the action runs.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DhcpServiceKindEnum>))]
public enum DhcpServiceKindEnum
{
    /// <summary>The DHCPv4 UDP transport (<c>Ninlil.Dhcp.Protocol.Dhcpv4.Dhcpv4UdpListener</c>).</summary>
    Dhcpv4,

    /// <summary>The DHCPv6 UDP transport (<c>Ninlil.Dhcp.Protocol.Dhcpv6.Dhcpv6UdpListener</c>).</summary>
    Dhcpv6,

    /// <summary>
    ///     The Router Advertisement raw ICMPv6 transport
    ///     (<c>Ninlil.Dhcp.Protocol.Ra.Icmpv6RaListener</c>).
    /// </summary>
    RouterAdvertisement,

    /// <summary>The read-only RFC 1350 TFTP server (<c>Ninlil.Dhcp.Server.Tftp.TftpServer</c>).</summary>
    Tftp,
}

/// <summary>
///     This record is one DHCP-family service's state, as returned by
///     <c>/api/dhcp-services</c>: its configured <c>enabled</c> flag (whether it starts at
///     boot) and whether it <c>isRunning</c>. The two can differ either way. A service
///     configured off can be running because it was started through this controller, and one
///     configured on can be stopped, either through this controller or, for
///     <c>Tftp</c> only, because it declined to bind (for example when
///     its root directory is missing).
/// </summary>
/// <param name="Kind">Which of the four DHCP-family services this status describes.</param>
/// <param name="Enabled">
///     Whether the service's <c>Enable</c> setting says it starts at boot. It is read from the
///     settings loaded at startup, so a saved change shows only after a restart.
/// </param>
/// <param name="IsRunning">Whether the service's listener is bound and serving traffic now.</param>
public record DhcpServiceStatus(DhcpServiceKindEnum Kind, bool Enabled, bool IsRunning);
