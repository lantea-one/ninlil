// Define our namespace.
namespace Ninlil.Dns.Common.Enum;

/// <summary>
///     Identifies an Extended DNS Error in an EDNS option. The values follow the IANA
///     Extended DNS Error Codes registry. The wire codec also preserves unassigned and private codes.
/// </summary>
public enum ExtendedDnsErrorCodeEnum : ushort
{
    /// <summary>The sender has no more specific diagnostic.</summary>
    Other = 0,

    /// <summary>The validator supports none of the DNSKEY algorithms offered.</summary>
    UnsupportedDnskeyAlgorithm = 1,

    /// <summary>The validator supports none of the DS digest types offered.</summary>
    UnsupportedDsDigestType = 2,

    /// <summary>The resolver serves expired data.</summary>
    StaleAnswer = 3,

    /// <summary>The answer differs from the data the resolver received.</summary>
    ForgedAnswer = 4,

    /// <summary>The validator cannot establish a security status.</summary>
    DnssecIndeterminate = 5,

    /// <summary>DNSSEC validation fails.</summary>
    DnssecBogus = 6,

    /// <summary>The signature is past its validity period.</summary>
    SignatureExpired = 7,

    /// <summary>The signature's validity period has not started.</summary>
    SignatureNotYetValid = 8,

    /// <summary>A required DNSKEY record is missing.</summary>
    DnskeyMissing = 9,

    /// <summary>A required record signature is missing.</summary>
    RrsigsMissing = 10,

    /// <summary>No usable DNSKEY has the zone key bit set.</summary>
    NoZoneKeyBitSet = 11,

    /// <summary>The response lacks a required proof of nonexistence.</summary>
    NsecMissing = 12,

    /// <summary>The resolver returns a cached failure.</summary>
    CachedError = 13,

    /// <summary>The server is not ready to answer.</summary>
    NotReady = 14,

    /// <summary>The server blocks the query under local policy.</summary>
    Blocked = 15,

    /// <summary>An external requirement prevents the server from answering.</summary>
    Censored = 16,

    /// <summary>The server applies filtering requested by the client.</summary>
    Filtered = 17,

    /// <summary>The client is not permitted to make this query.</summary>
    Prohibited = 18,

    /// <summary>The resolver serves an expired NXDOMAIN answer.</summary>
    StaleNxDomainAnswer = 19,

    /// <summary>The server is not authoritative for the name.</summary>
    NotAuthoritative = 20,

    /// <summary>The server does not support the requested operation.</summary>
    NotSupported = 21,

    /// <summary>The resolver cannot reach an authoritative server.</summary>
    NoReachableAuthority = 22,

    /// <summary>A network failure prevents resolution.</summary>
    NetworkError = 23,

    /// <summary>The server receives invalid data.</summary>
    InvalidData = 24,

    /// <summary>The signature expires before its inception time.</summary>
    SignatureExpiredBeforeValid = 25,

    /// <summary>The server cannot process the query in early data.</summary>
    TooEarly = 26,

    /// <summary>The NSEC3 iteration count exceeds the validator's limit.</summary>
    UnsupportedNsec3IterationsValue = 27,

    /// <summary>The server cannot comply with the requested policy.</summary>
    UnableToConformToPolicy = 28,

    /// <summary>The server synthesizes the answer.</summary>
    Synthesized = 29,

    /// <summary>The question uses an invalid query type.</summary>
    InvalidQueryType = 30,

    /// <summary>The request exceeds a rate limit.</summary>
    RateLimited = 31,

    /// <summary>The request exceeds a quota.</summary>
    OverQuota = 32,

    /// <summary>A negative trust anchor affects validation.</summary>
    NegativeTrustAnchor = 33,

    /// <summary>The server indicates a new delegation only.</summary>
    NewDelegationOnly = 34,

    /// <summary>An upstream DNS server blocks the query.</summary>
    BlockedByUpstreamDnsServer = 35,
}
