using System.Text.Json;
using System.Text.Json.Serialization;
using Ninlil.Dns.Common.Enum;

// Define our namespace.
namespace Ninlil.Web.Models;

/// <summary>
///     This class carries every writable field of a record, used to create a record
///     (<c>POST /api/zones/{zoneId}/records</c>) and to fully replace one
///     (<c>PUT /api/zones/{zoneId}/records/{id}</c>). An omitted answer policy field retains
///     its value on PUT. An explicit null clears that field.
/// </summary>
/// <param name="Name">
///     The record's owner name, a full name without a trailing dot. "@" means the zone's own name
///     (RFC 1035 §5.1) and is stored as that name. Any other name must be the zone's name or below
///     it, compared label by label and case-insensitively (RFC 4343); otherwise the API answers
///     400 with a suggestion. "www" is refused in zone "example.test" (use "www.example.test"), and
///     so is "wwwexample.test".
/// </param>
/// <param name="Type">The record's DNS TYPE.</param>
/// <param name="TimeToLiveSeconds">The record's time-to-live, in seconds.</param>
/// <param name="Data">
///     The record's type-specific data, shaped like the record type's data model: for example
///     <c>{ "address": "203.0.113.5" }</c> for an <c>A</c> record or
///     <c>{ "preference": 10, "exchange": "mail.example.com" }</c> for an <c>MX</c> record.
/// </param>
/// <param name="Class">The record's DNS CLASS. Defaults to <c>IN</c>, the only class in practical use.</param>
/// <param name="IsDisabled">Whether the record is disabled.</param>
/// <param name="Comments">Free-form operator notes about the record.</param>
/// <param name="ExcludeFromSync">
///     Whether the record is local-only: never sent in a zone transfer or cloud push, and never
///     overwritten or deleted by an incoming one.
/// </param>
public record RecordWriteRequest(
    string Name,
    DnsResourceRecordTypeEnum Type,
    uint TimeToLiveSeconds,
    JsonElement Data,
    DnsClassEnum Class = DnsClassEnum.Internet,
    bool IsDisabled = false,
    string Comments = null,
    bool ExcludeFromSync = false
)
{
    /// <summary>The enabled client group that can receive this address, or null for no group.</summary>
    public Guid? ClientGroupId
    {
        get;
        init
        {
            field = value;
            ClientGroupIdSpecified = true;
        }
    }

    /// <summary>The health-check priority from 0 through 65535, or null for an unmonitored address.</summary>
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    public int? FailoverPriority
    {
        get;
        init
        {
            field = value;
            FailoverPrioritySpecified = true;
        }
    }

    internal bool ClientGroupIdSpecified { get; private set; }

    internal bool FailoverPrioritySpecified { get; private set; }
}

/// <summary>
///     This class carries a record, as returned by the list, get and write endpoints under
///     <c>/api/zones/{zoneId}/records</c>.
/// </summary>
/// <param name="Id">The record identifier used for edits and deletion.</param>
/// <param name="ZoneId">The zone that contains the record.</param>
/// <param name="Name">The record's full owner name.</param>
/// <param name="Type">The resource record type that determines the shape of <paramref name="Data" />.</param>
/// <param name="Class">The DNS class.</param>
/// <param name="TimeToLiveSeconds">The time a resolver can cache this record, in seconds.</param>
/// <param name="Data">The type-specific record data.</param>
/// <param name="IsDisabled">Whether Ninlil omits the record from DNS answers.</param>
/// <param name="Comments">The operator's notes.</param>
/// <param name="ExcludeFromSync">Whether the record stays local during zone transfers and cloud sync.</param>
/// <param name="CreatedAtUtc">The UTC instant the record was stored.</param>
/// <param name="UpdatedAtUtc">The UTC instant of the latest edit, when available.</param>
/// <param name="DynamicRefreshedUtc">
///     The last refresh by dynamic update in UTC. A null value marks a static record, which
///     never expires through scavenging. This field is read-only.
/// </param>
/// <param name="ClientGroupId">The group that can receive this address, or null for no group.</param>
/// <param name="FailoverPriority">The health-check priority, or null for an unmonitored address.</param>
/// <param name="ManagedByFeature">The automated feature that manages this record, when present. Read-only.</param>
public record RecordDetail(
    Guid Id,
    Guid ZoneId,
    string Name,
    DnsResourceRecordTypeEnum Type,
    DnsClassEnum Class,
    uint TimeToLiveSeconds,
    JsonElement Data,
    bool IsDisabled,
    string Comments,
    bool ExcludeFromSync,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc,
    DateTimeOffset? DynamicRefreshedUtc,
    Guid? ClientGroupId = null,
    int? FailoverPriority = null,
    RecordManagedByFeatureEnum? ManagedByFeature = null
);
