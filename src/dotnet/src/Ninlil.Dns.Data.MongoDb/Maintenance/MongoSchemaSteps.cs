// Define our namespace.
namespace Ninlil.Dns.Data.MongoDb.Maintenance;

/// <summary>
///     This class lists, in order, the schema steps this build of Ninlil knows for MongoDB. A
///     schema step is a data reshaping that MongoDB, having no migrations, needs at startup (a
///     backfill), or a change of document shape that an older build would misread. The
///     <see cref="MongoStartupGuard" /> records each applied step in the
///     <c>NinlilDnsSchemaSteps</c> collection and refuses to start when that collection holds a
///     step this list does not contain, which means a newer Ninlil version has used the database.
///     Add a step to <see cref="Known" /> whenever a backfill is added or a document shape changes
///     in a way an older build would misread; never rename or remove one.
/// </summary>
public static class MongoSchemaSteps
{
    /// <summary>
    ///     This constant names the step that moves a legacy known-client identifier into its own
    ///     address document (see <see cref="DnsClientAddressLegacyBackfill" />).
    /// </summary>
    public const string DnsClientAddressLegacyBackfill = nameof(DnsClientAddressLegacyBackfill);

    /// <summary>
    ///     This constant names the step that links each cluster peer key to its peer (see
    ///     <see cref="ClusterKeyLinkLegacyBackfill" />).
    /// </summary>
    public const string ClusterKeyLinkLegacyBackfill = nameof(ClusterKeyLinkLegacyBackfill);

    /// <summary>
    ///     This constant names the step that marks zone change journal entries carrying the SOA
    ///     before and after each change. It has no backfill: entries written earlier keep no SOA
    ///     history. Recording it makes an older build refuse a database this version has used, as
    ///     the relational engines do after the matching migration.
    /// </summary>
    public const string ZoneJournalSoaHistory = nameof(ZoneJournalSoaHistory);

    /// <summary>
    ///     This constant names the step that marks filter list documents carrying
    ///     <c>AppliesToAllClients</c>. It has no backfill: a document without the field reads as
    ///     false. Recording it makes an older build refuse a database this version has used, since
    ///     an older build would ignore the field and block nothing for a globally blocked service.
    /// </summary>
    public const string FilterListAppliesToAllClients = nameof(FilterListAppliesToAllClients);

    /// <summary>
    ///     This constant names the step that gives each DHCP lease document the identifier of its
    ///     scope and deletes the leases of scopes that no longer exist (see
    ///     <see cref="DhcpLeaseScopeIdBackfill" />). An older build writes leases without a scope
    ///     identifier, which this version could not find. Recording the step makes an older build
    ///     refuse a database this version has used, as the relational engines do after the
    ///     migration.
    /// </summary>
    public const string DhcpLeaseScopeIdBackfill = nameof(DhcpLeaseScopeIdBackfill);

    /// <summary>
    ///     This constant names the step that makes the compound indexes on DHCP scope custom
    ///     options (scope, tag) and tag rule options (tag rule, tag) unique, as the relational
    ///     engines already have (see <see cref="DhcpCustomOptionUniqueIndexes" />). It guarantees
    ///     that the start is refused while either collection holds two documents with the same
    ///     owner and tag, and that the unique indexes exist once the step is recorded. It deletes
    ///     nothing. Recording it makes an older build refuse a database this version has used,
    ///     since an older build would write the duplicates the unique index rejects.
    /// </summary>
    public const string DhcpCustomOptionUniqueIndexes = nameof(DhcpCustomOptionUniqueIndexes);

    /// <summary>
    ///     This constant marks zones with secure dynamic update settings and DNS name claims.
    ///     A build that ignores either can lose zone settings or leave claims behind on zone deletion.
    /// </summary>
    public const string SecureDynamicUpdate = nameof(SecureDynamicUpdate);

    /// <summary>
    ///     Marks the zone aging settings and record refresh timestamps. A build that ignores
    ///     these fields can lose them when replacing a zone or record document.
    /// </summary>
    public const string RecordAging = nameof(RecordAging);

    /// <summary>Marks per-node statistics buckets, which require the new fields to identify each measurement.</summary>
    public const string StatisticsRollups = nameof(StatisticsRollups);

    /// <summary>
    ///     Marks discovered device origins and acknowledgement status, which older builds cannot read.
    /// </summary>
    public const string DiscoveredClients = nameof(DiscoveredClients);

    /// <summary>
    ///     Marks the unified notification collections and permission names, which older builds do
    ///     not recognize.
    /// </summary>
    public const string NotificationChannelsReplaceWebhookSubscriptions = nameof(
        NotificationChannelsReplaceWebhookSubscriptions
    );

    /// <summary>
    ///     A server that ignores DHCP allocation policies could hand out excluded addresses
    ///     or serve unknown clients. Existing scope documents need no backfill.
    /// </summary>
    public const string DhcpScopeAllocationPolicies = nameof(DhcpScopeAllocationPolicies);

    /// <summary>
    ///     A server that ignores the host-name conflict policy can refuse registrations configured
    ///     to use a suffix. Existing scope documents need no backfill.
    /// </summary>
    public const string DhcpScopeHostNameConflictPolicy = nameof(DhcpScopeHostNameConflictPolicy);

    /// <summary>
    ///     A build that ignores client and group scope would send other clients' queries
    ///     to private upstreams. Documents without these fields remain global.
    /// </summary>
    public const string ForwarderScope = nameof(ForwarderScope);

    /// <summary>
    ///     Marks zones that can carry an apex alias target. Older builds can lose the target
    ///     when replacing a zone document. Existing documents need no backfill.
    /// </summary>
    public const string ZoneAnameTarget = nameof(ZoneAnameTarget);

    /// <summary>
    ///     Marks records carrying client group and failover settings. A build that ignores the
    ///     client group can expose addresses to other clients. Existing documents need no backfill.
    /// </summary>
    public const string RecordAnswerPolicy = nameof(RecordAnswerPolicy);

    /// <summary>
    ///     Marks user documents with zone grants. A build that ignores the field gives scoped
    ///     accounts access to every zone their permissions allow. Missing fields remain unrestricted.
    /// </summary>
    public const string UserZoneGrants = nameof(UserZoneGrants);

    /// <summary>Marks log event timestamps stored as UTC ticks for chronological queries.</summary>
    public const string LogTimestampUtcTicks = nameof(LogTimestampUtcTicks);

    /// <summary>
    ///     This property contains every step this build knows, in the order they run.
    /// </summary>
    public static IReadOnlyList<string> Known { get; } =
    [
        DnsClientAddressLegacyBackfill,
        ClusterKeyLinkLegacyBackfill,
        ZoneJournalSoaHistory,
        FilterListAppliesToAllClients,
        DhcpLeaseScopeIdBackfill,
        DhcpCustomOptionUniqueIndexes,
        SecureDynamicUpdate,
        RecordAging,
        StatisticsRollups,
        DiscoveredClients,
        NotificationChannelsReplaceWebhookSubscriptions,
        DhcpScopeAllocationPolicies,
        DhcpScopeHostNameConflictPolicy,
        ForwarderScope,
        ZoneAnameTarget,
        RecordAnswerPolicy,
        UserZoneGrants,
        LogTimestampUtcTicks,
    ];
}
