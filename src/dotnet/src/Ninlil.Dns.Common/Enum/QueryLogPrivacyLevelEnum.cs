using Ninlil.Common.Extension.Converter;
using Ninlil.Common.Serializer.Attribute;

// Define our namespace.
namespace Ninlil.Dns.Common.Enum;

/// <summary>
///     This enumeration lists the privacy levels of the persistent query log: one 0-3 scale that
///     controls how much of each answered query is written to storage. One scale covers
///     full logging, redacted domain names and anonymized client addresses, so there is a single
///     setting to reason about. Each level applies every redaction of the level below it plus
///     its own, so there are never two settings that could disagree.
///     <para>
///         The level in effect when a query is answered is the one applied. It is a write-time
///         decision, not a display filter: a field that was never written cannot be recovered by
///         a later level change. <c>Server.QueryLog.DnsQueryLogSubscriber</c> explains this.
///     </para>
/// </summary>
[JsonConverter<EnumDescriptionJsonConverter<QueryLogPrivacyLevelEnum>>]
public enum QueryLogPrivacyLevelEnum : byte
{
    /// <summary>
    ///     The default level retains the queried name, client details, matched rule and
    ///     answer preview when available.
    /// </summary>
    [System.Runtime.Serialization.EnumMember(Value = "Full")]
    Full = 0,

    /// <summary>
    ///     Omits the queried name, matched rule and answer preview. The log retains the
    ///     client address, record type, response code and policy and upstream labels.
    /// </summary>
    [System.Runtime.Serialization.EnumMember(Value = "DomainRedacted")]
    DomainRedacted = 1,

    /// <summary>
    ///     Domain names are redacted (as in <see cref="DomainRedacted" />) and the client is
    ///     anonymized: only its subnet is stored, with the last octet (IPv4) or last 64 bits (IPv6)
    ///     set to zero. <c>Server.QueryLog.DnsQueryLogSubscriber</c> explains why this uses subnet
    ///     truncation instead of a hash.
    /// </summary>
    [System.Runtime.Serialization.EnumMember(Value = "ClientAnonymized")]
    ClientAnonymized = 2,

    /// <summary>
    ///     Omits the client address entirely, along with the client identifier and all fields
    ///     hidden by <see cref="DomainRedacted" />. The log retains resolution metadata,
    ///     including the answer source, elapsed time and policy and upstream labels.
    /// </summary>
    [System.Runtime.Serialization.EnumMember(Value = "FullyAnonymous")]
    FullyAnonymous = 3,
}
